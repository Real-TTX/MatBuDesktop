using System.Text.Json;
using System.Text.Json.Serialization;

namespace MatBuDesktop.Core.Infrastructure;

/// <summary>A small file with one object. It is written beside the old one and then takes its place, so a power cut never leaves half of it.</summary>
public sealed class JsonFile<T>(string path) where T : class, new()
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new JsonStringEnumConverter() } };
    private readonly Lock _gate = new();
    private T? _value;

    public T Read()
    {
        lock (_gate) return _value ??= Load();
    }

    public T Update(Func<T, T> change)
    {
        lock (_gate)
        {
            var next = change(_value ?? Load());
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var stream = new FileStream(path + ".new", FileMode.Create, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, next, Options);
                stream.Flush(flushToDisk: true);
            }
            TakePlace();
            return _value = next;
        }
    }

    /// <summary>On Windows nothing takes the place of a file that somebody is reading, a virus scanner for one. That is over in a moment.</summary>
    private void TakePlace()
    {
        for (var round = 1; ; round++)
        {
            try { File.Move(path + ".new", path, overwrite: true); return; }
            catch (Exception exception) when (round < 20 && exception is (IOException or UnauthorizedAccessException)) { Thread.Sleep(25); }
        }
    }

    private T Load()
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Options) ?? new T() : new T(); }
        catch (JsonException)
        {
            // Kept for whoever wants to look; MatBu begins again with the preset.
            File.Move(path, path + ".broken", overwrite: true);
            return new T();
        }
    }
}
