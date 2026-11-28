"""Reproduce the uploaded Colab experiment offline; no training takes place in the web app."""

import argparse
import hashlib
import json
import re
from pathlib import Path

import joblib
import numpy as np
import pandas as pd
from joblib import Parallel, delayed
from sklearn.compose import ColumnTransformer
from sklearn.ensemble import (
    GradientBoostingRegressor,
    RandomForestRegressor,
    StackingRegressor,
)
from sklearn.linear_model import Ridge
from sklearn.metrics import mean_absolute_error, r2_score, root_mean_squared_error
from sklearn.model_selection import (
    KFold,
    ParameterGrid,
    ParameterSampler,
    train_test_split,
)
from sklearn.preprocessing import OneHotEncoder
from xgboost import XGBRegressor


def parse_number(value, price=False):
    text = str(value).lower().replace(",", "")
    if not price:
        span = re.search(r"(\d+(?:\.\d+)?)\s*[-–]\s*(\d+(?:\.\d+)?)", text)
        if span:
            return (float(span[1]) + float(span[2])) / 2
    match = re.search(r"\d+(?:\.\d+)?", text)
    if not match:
        return np.nan
    factor = (
        (100000 if "lakh" in text else 1000 if "thousand" in text else 1)
        if price
        else 1
    )
    return float(match[0]) * factor


def prepare(csv):
    df = pd.read_csv(csv)
    df["Price"] = df.Price.map(lambda v: parse_number(v, price=True))
    df["Area"] = df.Area.map(parse_number)
    df = df.dropna(subset=["Location", "Area", "Bed", "Bath", "Price"]).copy()
    df = df[(df.Price > 0) & (df.Area > 0) & (df.Bed >= 0) & (df.Bath >= 0)].copy()
    parts = df.Location.map(
        lambda s: [p.strip().lower() for p in s.split(",") if p.strip()]
    )
    df["Clean_Location"] = parts.map(lambda p: p[-2] if len(p) >= 2 else p[0])
    counts = df.Clean_Location.value_counts()
    df.loc[df.Clean_Location.map(counts) < 10, "Clean_Location"] = "other"
    df["Space_per_Bed"] = df.Area / df.Bed.replace(0, 1)
    df["Bed_Bath_Ratio"] = df.Bed / df.Bath.replace(0, 1)
    df["Total_Rooms"] = df.Bed + df.Bath
    df["Area_per_Room"] = df.Area / df.Total_Rooms.replace(0, 1)
    groups = []
    for _, group in df.groupby("Clean_Location"):
        if len(group) >= 10:
            for column in ["Area", "Price"]:
                low, high = group[column].quantile([0.25, 0.75])
                spread = 1.5 * (high - low)
                group = group[group[column].between(low - spread, high + spread)]
        groups.append(group)
    return pd.concat(groups, ignore_index=True)


def tune(candidates, x, y, jobs):
    # The same five folds and candidate order as sklearn's searches. Fit once per
    # fold for candidates differing only in round count; score each exact tree prefix.
    groups = {}
    for candidate in candidates:
        params = dict(candidate)
        rounds = params.pop("n_estimators")
        key = tuple(sorted(params.items()))
        groups.setdefault(key, set()).add(rounds)

    def fold(key, rounds, train, valid):
        model = XGBRegressor(
            **dict(key),
            n_estimators=max(rounds),
            random_state=42,
            objective="reg:squarederror",
            n_jobs=1
        )
        model.fit(x[train], y[train])
        return [
            (
                key,
                n,
                r2_score(y[valid], model.predict(x[valid], iteration_range=(0, n))),
            )
            for n in rounds
        ]

    scores = {}
    for result in Parallel(n_jobs=jobs, prefer="threads", verbose=5)(
        delayed(fold)(key, rounds, a, b)
        for key, rounds in groups.items()
        for a, b in KFold(5).split(x)
    ):
        for key, n, score in result:
            scores.setdefault((key, n), []).append(score)

    def score(params):
        key = tuple(sorted((k, v) for k, v in params.items() if k != "n_estimators"))
        return np.mean(scores[key, params["n_estimators"]])

    return max(candidates, key=score)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("csv", type=Path)
    parser.add_argument("work", type=Path)
    parser.add_argument("--jobs", type=int, default=2)
    args = parser.parse_args()
    args.work.mkdir(parents=True, exist_ok=True)
    df = prepare(args.csv)
    columns = [
        "Area",
        "Bed",
        "Bath",
        "Clean_Location",
        "Space_per_Bed",
        "Bed_Bath_Ratio",
        "Total_Rooms",
        "Area_per_Room",
    ]
    train, test = train_test_split(df, test_size=0.20, random_state=42)
    encoder = ColumnTransformer(
        [
            (
                "location",
                OneHotEncoder(handle_unknown="ignore", sparse_output=False),
                ["Clean_Location"],
            )
        ],
        remainder="passthrough",
    )
    x = encoder.fit_transform(train[columns])
    xt = encoder.transform(test[columns])
    y = np.log1p(train.Price.to_numpy())
    stage1 = dict(
        n_estimators=[300, 500, 700, 900],
        learning_rate=[0.01, 0.03, 0.05, 0.08],
        max_depth=[3, 4, 5, 6, 7, 8],
        min_child_weight=[1, 2, 3, 5],
        subsample=[0.7, 0.8, 0.9, 1.0],
        colsample_bytree=[0.7, 0.8, 0.9, 1.0],
    )
    print("Starting search", df.shape, x.shape, flush=True)
    best = tune(
        list(ParameterSampler(stage1, n_iter=30, random_state=42)), x, y, args.jobs
    )
    print("Stage 1", best, flush=True)
    # As in the notebook, Stage 2 uses the base estimator's defaults for subsampling.
    grid = {
        key: [max(minimum, best[key] - step), best[key], best[key] + step]
        for key, step, minimum in [
            ("n_estimators", 100, 100),
            ("learning_rate", 0.01, 0.01),
            ("max_depth", 1, 2),
            ("min_child_weight", 1, 1),
        ]
    }
    params = tune(list(ParameterGrid(grid)), x, y, args.jobs)
    print("Stage 2", params, flush=True)
    rf = RandomForestRegressor(
        n_estimators=500, max_features=0.8, random_state=42, n_jobs=args.jobs
    )
    gb = GradientBoostingRegressor(
        n_estimators=500,
        learning_rate=0.03,
        max_depth=4,
        subsample=0.9,
        random_state=42,
    )
    xgb = XGBRegressor(
        **params, objective="reg:squarederror", random_state=42, n_jobs=args.jobs
    )
    stack = StackingRegressor(
        estimators=[("rf", rf), ("xgb", xgb), ("gb", gb)],
        final_estimator=Ridge(alpha=1.0),
        cv=5,
        n_jobs=1,
    )
    metrics = {}
    best_score = -np.inf
    for name, model in [
        ("Random forest", rf),
        ("Tuned XGBoost", xgb),
        ("Gradient boosting", gb),
        ("Stacking ensemble", stack),
    ]:
        model.fit(x, y)
        pred = np.maximum(np.expm1(model.predict(xt)), 0)
        metrics[name] = dict(
            r2=float(r2_score(test.Price, pred)),
            mae=float(mean_absolute_error(test.Price, pred)),
            rmse=float(root_mean_squared_error(test.Price, pred)),
        )
        print(name, metrics[name], flush=True)
        if metrics[name]["r2"] > best_score:
            best_score = metrics[name]["r2"]
            joblib.dump(model, args.work / "best.joblib", compress=3)
            test[["Clean_Location", "Area", "Bed", "Bath"]].assign(
                expected=pred
            ).to_csv(args.work / "parity.csv", index=False)
    selected = max(metrics, key=lambda name: metrics[name]["r2"])
    meta = dict(
        model=selected,
        categories=list(encoder.named_transformers_["location"].categories_[0]),
        bounds={
            k: [float(train[k].min()), float(train[k].max())]
            for k in ["Area", "Bed", "Bath"]
        },
        trainRows=len(train),
        testRows=len(test),
        metrics=metrics,
        stage1=best,
        stage2=params,
        datasetSha256=hashlib.sha256(args.csv.read_bytes()).hexdigest(),
    )
    (args.work / "metadata.json").write_text(
        json.dumps(meta, indent=2), encoding="utf-8"
    )


if __name__ == "__main__":
    main()
