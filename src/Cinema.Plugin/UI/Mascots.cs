using System.Numerics;
using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

namespace Cinema.Plugin.UI;

/// <summary>The cats: the calico usher, the camera cat and the headphone kitten.</summary>
internal enum Cat { CalicoUsher, CameraCat, HeadphoneKitten }

/// <summary>
/// A117: the pictures on the header cards, embedded in the plugin. Dalamud's texture provider loads each one when
/// it is first drawn, shares it, and frees it when it is no longer used or the plugin unloads.
/// </summary>
internal sealed class Mascots(ITextureProvider textures)
{
    private static readonly Assembly Own = typeof(Mascots).Assembly;

    /// <summary>Draws the picture, or an empty space of the same size while it loads (or if it can't).</summary>
    public void Draw(Cat cat, float size)
    {
        var file = cat switch { Cat.CalicoUsher => "calico", Cat.CameraCat => "camera", _ => "headphones" } + "-ready.png";
        var wrap = textures.GetFromManifestResource(Own, "Cinema.Mascots." + file).GetWrapOrDefault();
        if (wrap is null) ImGui.Dummy(new Vector2(size));
        else ImGui.Image(wrap.Handle, new Vector2(size));
    }
}
