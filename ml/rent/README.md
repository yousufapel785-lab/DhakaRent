# Dhaka monthly rent estimate

Sign in as a Tenant and open **AI rent estimate** from the sidebar. Select the neighborhood, enter the floor area in square feet and the bedroom and bathroom counts, and choose **Estimate monthly rent**. From an available residential listing, **Compare rent with AI** fills in its details and compares the result with the owner's asking rent. If the listing's area has no exact match, choose the correct neighborhood or **Other Dhaka neighborhood**. Only the tenant who requested an estimate can reopen its result URL.

For a demo, try Mirpur, 850 sq ft, two bedrooms and one bathroom. The included model estimates **৳13,056/month**. A listing asking ৳22,000/month would show **৳8,944 above** the estimate. Changing the asking rent alone does not change the prediction.

## Model and evaluation

The supplied Colab notebook contained the training procedure. The bundled model was fitted again using the supplied Dhaka CSV. The program cleans location, area and price, groups rare locations, filters neighborhood outliers, and learns log monthly rent. It compares random forest, two-stage tuned XGBoost, gradient boosting and a stack that combines their predictions using ridge regression. The stack achieved the highest test R². Its four inputs determine the neighborhood indicators and seven numeric features. Condition, furniture, contract terms and date are outside this model's inputs.

| Data or metric | Result |
| --- | ---: |
| Source rows | 28,800 |
| Rows after filtering | 26,769 |
| Training / test rows | 21,415 / 5,354 |
| Test R² | 0.8836 |
| Mean absolute error | ৳2,425/month |
| Root mean squared error | ৳5,584/month |
| Maximum deployed model difference from Python on the test split | ৳0.74 before rounding (upper bound) |

R² measures variation in observed rents explained on this split. The mean absolute error describes the average size of a miss. The notebook applies area and price outlier filtering before its random split, repeated listings can cross the split, and the split is also used to select the winning model. These choices can make the score optimistic for genuinely new listings. The data describes asking rents. It does not establish a fair price or a future agreed rent.

## Running the site

The web project embeds the compressed ONNX graph and its matching metadata. Restore NuGet packages and start the existing .NET 10 web app with its configured database. The server loads the graph on first prediction and reuses it. The website runs inference locally without Python or an API key. Each successful prediction records the inputs, model version, estimate and optional asking-rent snapshot in the existing RentPredictionHistories table.

## Reproducing the artifact

Use Python 3.12 in a separate environment and supply the original houserentdhaka.csv. From the repository root, run the following with a local working directory outside the repository.

```sh
python -m pip install -r ml/rent/requirements.txt
python ml/rent/train.py /path/to/houserentdhaka.csv /path/to/rent-work --jobs 2
python ml/rent/export.py /path/to/rent-work DhakaRent.Web.UI/RentModel
```

The training step writes the fitted estimator, test predictions and metadata. Export takes the locally trained estimator and packages neighborhood encoding, feature calculations, regression and conversion back to BDT in a single graph. It verifies all test predictions against Python before writing the graph and metadata. Only load a joblib file produced by your own trusted training run. The bundled rent.json records the dataset SHA-256, fitted input ranges, chosen hyperparameters and scores.
