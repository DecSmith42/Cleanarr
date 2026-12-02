using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cleanarr.Components.Settings;

/// <summary>
///     Tells whether a settings form has unsaved edits by comparing the form model with a copy of the state it was last
///     loaded or saved with. Display only: it never decides what is saved.
/// </summary>
internal sealed class EditSnapshot
{
    private static readonly JsonSerializerOptions Options = new()
    {
        // A numeric field can hold NaN or infinity, which the default options refuse to write.
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private string? _baseline;

    /// <summary>Records <paramref name="model" /> as the state with nothing left to save.</summary>
    public void Reset(object model) =>
        _baseline = Serialize(model);

    /// <summary>
    ///     True when <paramref name="model" /> differs from the recorded state. False before anything is recorded,
    ///     because a form that never loaded has nothing to lose.
    /// </summary>
    public bool IsChanged(object model) =>
        _baseline is not null && !string.Equals(Serialize(model), _baseline, StringComparison.Ordinal);

    private static string Serialize(object model) =>
        JsonSerializer.Serialize(model, model.GetType(), Options);
}
