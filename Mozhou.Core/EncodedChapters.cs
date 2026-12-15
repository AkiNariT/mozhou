using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Mozhou.Core;

public sealed partial class ProjectStore
{
    private EncodedChapters? _encodedChapters;

    private byte[] SerializeManuscript(NovelProject project)
    {
        if (project.Entries.Sum(entry => (long)entry.Content.Length) < 128 * 1024)
        {
            _encodedChapters = null;
            return JsonSerializer.SerializeToUtf8Bytes(project, JsonOptions);
        }
        return (_encodedChapters ??= new EncodedChapters()).Serialize(project);
    }

    // The sole writer serializes the whole project with the usual options. Only
    // entry.Content may reuse a JSON token, and only for the same immutable string
    // instance. Every other field, including dates, links and images, is reserialized.
    private sealed class EncodedChapters : JsonConverter<string>
    {
        private readonly JsonSerializerOptions _options;
        private WeakReference<byte[]>? _previous;
        private byte[]? _source;
        private Dictionary<string,(int Start,int Length)>? _prior;
        private Dictionary<string,(int Start,int Length)> _tokens = new(ReferenceEqualityComparer.Instance);

        public EncodedChapters()
        {
            var resolver = new DefaultJsonTypeInfoResolver();
            resolver.Modifiers.Add(type =>
            {
                if (type.Type == typeof(NovelEntry))
                    type.Properties.Single(property => property.Name == nameof(NovelEntry.Content)).CustomConverter = this;
            });
            _options = new JsonSerializerOptions(JsonOptions) { TypeInfoResolver = resolver };
        }

        public byte[] Serialize(NovelProject project)
        {
            _previous?.TryGetTarget(out _source);
            _prior = _tokens;
            _tokens = new(ReferenceEqualityComparer.Instance);
            try
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(project, _options);
                _previous = new(bytes);
                return bytes;
            }
            catch
            {
                _previous = null;
                _tokens.Clear();
                throw;
            }
            finally { _source = null; _prior = null; }
        }

        public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetString();

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
        {
            if (value.Length < 1024) { writer.WriteStringValue(value); return; }
            int start = checked((int)(writer.BytesCommitted + writer.BytesPending));
            if (_source != null && _prior!.TryGetValue(value, out var segment))
            {
                // Offsets come solely from our own immediately preceding serialization.
                // No slices from a user-provided file or a restored archive are accepted.
                var encoded = _source.AsSpan(segment.Start,segment.Length);
                if (encoded is [34, .., 34]) writer.WriteRawValue(encoded,skipInputValidation:true);
                else writer.WriteStringValue(value);
            }
            else writer.WriteStringValue(value);
            _tokens[value] = (start, checked((int)(writer.BytesCommitted + writer.BytesPending)) - start);
        }
    }
}
