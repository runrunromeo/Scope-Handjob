using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScopeHandjob
{
    /// <summary>The pose files' JSON, same format as the SPT 4.1.6 build writes (that one uses the game's Newtonsoft, which
    /// SPT 5.0 mods cannot use): a poses file can be carried from one to the other.</summary>
    internal static class Json
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            IncludeFields = true,
            WriteIndented = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals | JsonNumberHandling.AllowReadingFromString,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // part names keep & and + readable, as before
        };

        internal static T Read<T>(string text) => JsonSerializer.Deserialize<T>(text, Options);

        internal static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    }
}
