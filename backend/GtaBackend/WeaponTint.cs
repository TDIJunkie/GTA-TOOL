using CodeWalker.GameFiles;

namespace GtaBackend;

/// <summary>
/// Waffen-Tönung: Die Farbtextur vieler Waffen ist fast weiß. Ihr Alpha-Kanal (32–160) wählt die Spalte einer Palette (…_dpal),
/// die Zeile ist die Tönung (Weapon Tint, 0 = Standard) – die Palettenfarbe wird mit der Textur multipliziert.
/// Alpha 255 = keine Tönung (so machen es Rockstars eigene Skins wie w_pi_combatpistol_luxe).
/// </summary>
public static class WeaponTint
{
    static readonly uint Palette = JenkHash.GenHash("texturesamplerdiffpal"), Diffuse = JenkHash.GenHash("diffusesampler");

    /// <summary>Farbtextur und Palette eines Materials (pal = null: Material ohne Tönung).</summary>
    public static (string diff, string pal) Names(ShaderFX sh)
    {
        var ps = sh?.ParametersList?.Parameters;
        var hs = sh?.ParametersList?.Hashes;
        string d = null, p = null;
        for (int i = 0; ps != null && hs != null && i < ps.Length && i < hs.Length; i++)
        {
            if (ps[i].DataType != 0 || ps[i].Data is not TextureBase tb || string.IsNullOrEmpty(tb.Name)) continue;
            if ((uint)hs[i] == Diffuse) d ??= tb.Name; else if ((uint)hs[i] == Palette) p ??= tb.Name;
        }
        return (d, p);
    }

    /// <summary>Standard-Tönung in die Pixel (BGRA) einrechnen, danach ist die Textur deckend. false = nichts zu tun.</summary>
    public static bool Bake(byte[] px, Texture palette)
    {
        var (pal, pw, _) = Textures.PixelsMax(palette, 4096);
        if (pal == null || pal.Length < pw * 4) return false;
        bool any = false;
        for (int i = 0; i + 3 < px.Length; i += 4)
        {
            int a = px[i + 3];
            if (a >= 32 && a <= 160)
            {
                int c = Math.Min(pw - 1, (a - 32) * pw / 128) * 4;
                for (int k = 0; k < 3; k++) px[i + k] = (byte)(px[i + k] * pal[c + k] / 255);
                any = true;
            }
            px[i + 3] = 255;
        }
        return any;
    }
}
