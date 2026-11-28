using System.IO.Compression;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;

namespace DhakaRent.Web.UI.Services;

public sealed record EstimateMetrics(double R2, double Mae, double Rmse);
public sealed record RentModelInfo(string Model, string Version, string[] Categories,
    Dictionary<string, double[]> Bounds, Dictionary<string, EstimateMetrics> Metrics, int TestRows);

public sealed class DhakaRentEstimator : IDisposable
{
    private readonly Lazy<InferenceSession> _session = new(LoadGraph);
    public RentModelInfo Info { get; }

    public DhakaRentEstimator()
    {
        using var stream = Resource("rent.json");
        Info = JsonSerializer.Deserialize<RentModelInfo>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException("Missing rent model metadata.");
    }

    public int LocationIndex(string? area) =>
        Array.FindIndex(Info.Categories, c => string.Equals(c, area?.Trim(), StringComparison.OrdinalIgnoreCase));

    public decimal Predict(int location, decimal area, int beds, int baths)
    {
        using var neighborhood = OrtValue.CreateTensorValueFromMemory(new long[] { location }, new long[] { 1, 1 });
        using var dimensions = OrtValue.CreateTensorValueFromMemory(new double[] { (double)area, beds, baths }, new long[] { 1, 3 });
        using var options = new RunOptions();
        using var output = _session.Value.Run(options, new[] { "neighborhood", "dimensions" },
            new[] { neighborhood, dimensions }, new[] { "monthly_bdt" });
        var value = output[0].GetTensorDataAsSpan<double>()[0];
        if (!double.IsFinite(value) || value < 0 || value > 100_000_000)
            throw new InvalidDataException("Invalid model output.");
        return decimal.Round((decimal)value, 0, MidpointRounding.AwayFromZero);
    }

    private static Stream Resource(string name) => typeof(DhakaRentEstimator).Assembly
        .GetManifestResourceStream("DhakaRent.RentModel." + name) ?? throw new FileNotFoundException(name);

    private static InferenceSession LoadGraph()
    {
        using var resource = Resource("rent.onnx.gz");
        using var gzip = new GZipStream(resource, CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        gzip.CopyTo(buffer);
        using var options = new Microsoft.ML.OnnxRuntime.SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
        return new InferenceSession(buffer.ToArray(), options);
    }

    public void Dispose()
    {
        if (_session.IsValueCreated) _session.Value.Dispose();
    }
}
