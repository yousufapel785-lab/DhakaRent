"""Export the chosen local training result as a portable, self-contained inference graph."""

import argparse
import copy
import gzip
import hashlib
import json
from pathlib import Path

import joblib
import numpy as np
import onnx
import onnxruntime as ort
import pandas as pd
from onnx import TensorProto as T, compose, helper as h, numpy_helper
from sklearn.ensemble import RandomForestRegressor, StackingRegressor
from skl2onnx import to_onnx
from xgboost import XGBRegressor


def xgboost_tree_node(estimator, source, output):
    # XGBoost's native numeric splits are strict '<'; leaves already include learning rate.
    raw = json.loads(estimator.get_booster().save_raw(raw_format="json"))
    learner = raw["learner"]
    forest = learner["gradient_booster"]["model"]["trees"]
    base = float(learner["learner_model_param"]["base_score"].strip("[]"))
    attrs = {
        k: []
        for k in (
            "nodes_treeids",
            "nodes_nodeids",
            "nodes_featureids",
            "nodes_modes",
            "nodes_values",
            "nodes_truenodeids",
            "nodes_falsenodeids",
            "nodes_missing_value_tracks_true",
            "target_treeids",
            "target_nodeids",
            "target_ids",
            "target_weights",
        )
    }
    for tid, tree in enumerate(forest):
        for nid, (left, right, feature, value, default, split_type) in enumerate(
            zip(
                tree["left_children"],
                tree["right_children"],
                tree["split_indices"],
                tree["split_conditions"],
                tree["default_left"],
                tree["split_type"],
                strict=True,
            )
        ):
            if split_type != 0:
                raise ValueError("Unsupported categorical tree split")
            leaf = left == -1
            for key, item in zip(
                list(attrs)[:8],
                (
                    tid,
                    nid,
                    feature if not leaf else 0,
                    "LEAF" if leaf else "BRANCH_LT",
                    0.0 if leaf else value,
                    max(left, 0),
                    max(right, 0),
                    int(default),
                ),
                strict=True,
            ):
                attrs[key].append(item)
            if leaf:
                attrs["target_treeids"].append(tid)
                attrs["target_nodeids"].append(nid)
                attrs["target_ids"].append(0)
                attrs["target_weights"].append(value)
    return h.make_node(
        "TreeEnsembleRegressor",
        [source],
        [output],
        domain="ai.onnx.ml",
        n_targets=1,
        base_values=[base],
        **attrs,
    )


def export(work, output):
    meta = json.loads((work / "metadata.json").read_text())
    # Only load the trusted model written by our own offline train.py run.
    model = joblib.load(work / "best.joblib")
    locations = meta["categories"]
    n = len(locations)
    nodes, init = [], []

    def const(name, value, dtype):
        init.append(numpy_helper.from_array(np.array(value, dtype=dtype), name))
        return name

    def node(op, inputs, name, **attrs):
        nodes.append(h.make_node(op, inputs, [name], **attrs))
        return name

    hot = node(
        "OneHotEncoder",
        ["neighborhood"],
        "encoded",
        domain="ai.onnx.ml",
        cats_int64s=list(range(n)),
        zeros=0,
    )
    flat = node("Flatten", [hot], "locations", axis=1)
    # Calculate ratios in float64 as pandas does, then cast for the fitted trees.
    flat = node("Cast", [flat], "locations64", to=T.DOUBLE)
    area, bed, bath = [
        node("Gather", ["dimensions", const("i" + str(i), [i], np.int64)], name, axis=1)
        for i, name in enumerate(["area", "bed", "bath"])
    ]
    rooms = node("Add", [bed, bath], "rooms")
    one = const("one", [1.0], np.float64)
    numeric = [
        area,
        bed,
        bath,
        node("Div", [area, node("Max", [bed, one], "bed_divisor")], "space_per_bed"),
        node("Div", [bed, node("Max", [bath, one], "bath_divisor")], "bed_bath_ratio"),
        rooms,
        node(
            "Div", [area, node("Max", [rooms, one], "rooms_divisor")], "area_per_room"
        ),
    ]
    features = node(
        "Cast",
        [node("Concat", [flat, *numeric], "features64", axis=1)],
        "features",
        to=T.FLOAT,
    )

    def sklearn_output(base, prefix):
        sub = compose.add_prefix(
            to_onnx(base, np.zeros((1, n + 7), dtype=np.float32), target_opset=17),
            prefix,
        )
        node("Identity", [features], sub.graph.input[0].name)
        nodes.extend(sub.graph.node)
        init.extend(sub.graph.initializer)
        return node("Cast", [sub.graph.output[0].name], prefix + "log64", to=T.DOUBLE)

    predictions = []
    for i, base in enumerate(
        model.estimators_ if isinstance(model, StackingRegressor) else [model]
    ):
        prefix = f"m{i}_"
        if isinstance(base, XGBRegressor):
            out = prefix + "prediction"
            nodes.append(xgboost_tree_node(base, features, out))
            predictions.append(node("Cast", [out], prefix + "log64", to=T.DOUBLE))
        elif isinstance(base, RandomForestRegressor):
            # TreeEnsembleRegressor accumulates in float32. Average small groups of trees
            # and combine their contributions in float64 to preserve sklearn's precision.
            parts = []
            for start in range(0, len(base.estimators_), 20):
                group = copy.copy(base)
                group.estimators_ = base.estimators_[start : start + 20]
                group.n_estimators = len(group.estimators_)
                name = prefix + f"group{start}_"
                average = sklearn_output(group, name)
                weight = const(
                    name + "weight",
                    [group.n_estimators / len(base.estimators_)],
                    np.float64,
                )
                parts.append(node("Mul", [average, weight], name + "weighted"))
            predictions.append(node("Sum", parts, prefix + "log64"))
        else:
            predictions.append(sklearn_output(base, prefix))
    if isinstance(model, StackingRegressor):
        joined = node("Concat", predictions, "base_logs", axis=1)
        weights = const(
            "ridge_weights", model.final_estimator_.coef_.reshape(-1, 1), np.float64
        )
        log_rent = node(
            "Add",
            [
                node("MatMul", [joined, weights], "weighted"),
                const(
                    "ridge_intercept", [model.final_estimator_.intercept_], np.float64
                ),
            ],
            "log_rent",
        )
    else:
        log_rent = predictions[0]
    rent = node("Sub", [node("Exp", [log_rent], "exp_rent"), one], "rent")
    node("Max", [rent, const("zero", [0.0], np.float64)], "monthly_bdt")
    graph = h.make_graph(
        nodes,
        "DhakaRent",
        [
            h.make_tensor_value_info("neighborhood", T.INT64, [None, 1]),
            h.make_tensor_value_info("dimensions", T.DOUBLE, [None, 3]),
        ],
        [h.make_tensor_value_info("monthly_bdt", T.DOUBLE, [None, 1])],
        init,
    )
    artifact = h.make_model(
        graph,
        opset_imports=[h.make_opsetid("", 17), h.make_opsetid("ai.onnx.ml", 1)],
        ir_version=9,
    )
    onnx.checker.check_model(artifact)
    data = artifact.SerializeToString()
    options = ort.SessionOptions()
    options.intra_op_num_threads = 1
    session = ort.InferenceSession(data, options, providers=["CPUExecutionProvider"])
    test = pd.read_csv(work / "parity.csv")
    actual = session.run(
        None,
        {
            "neighborhood": test.Clean_Location.map(locations.index)
            .to_numpy(np.int64)
            .reshape(-1, 1),
            "dimensions": test[["Area", "Bed", "Bath"]].to_numpy(np.float64),
        },
    )[0].ravel()
    error = float(np.max(np.abs(actual - test.expected)))
    print("Max absolute difference from fitted Python model (BDT):", error, flush=True)
    if not np.isfinite(actual).all() or error > 2:
        raise ValueError("ONNX parity check failed")
    meta["version"] = "dhaka-" + hashlib.sha256(data).hexdigest()[:12]
    meta["maxExportDifferenceBdt"] = error
    output.mkdir(parents=True, exist_ok=True)
    (output / "rent.onnx.gz").write_bytes(gzip.compress(data, compresslevel=6, mtime=0))
    (output / "rent.json").write_text(
        json.dumps(meta, indent=2) + "\n", encoding="utf-8"
    )


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("work", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    export(args.work, args.output)
