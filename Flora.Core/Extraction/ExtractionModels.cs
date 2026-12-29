using System;
using System.Collections.Generic;
using CUE4Parse_Conversion.Meshes;
using CUE4Parse_Conversion.Textures;

namespace Flora.Core.Extraction;

public enum AssetKind
{
    Mesh,
    Texture,
    Audio,
}

public sealed class ExtractionOptions
{
    public string OutputDirectory { get; set; } = "";
    public int Jobs { get; set; } = 1;
    public bool DryRun { get; set; }
    public bool FailFast { get; set; }

    public EMeshFormat MeshFormat { get; set; } = EMeshFormat.Gltf2;
    public ELodFormat LodFormat { get; set; } = ELodFormat.FirstLod;
    public bool ExportMaterials { get; set; } = true;
    public bool ExportMorphTargets { get; set; } = true;

    public ETextureFormat TextureFormat { get; set; } = ETextureFormat.Png;
    public bool Hdr { get; set; } = true;

    public bool RawAudio { get; set; }
}

public sealed class ExportOutcome
{
    public bool Success { get; set; }
    public List<string> Files { get; } = new();
    public List<string> Warnings { get; } = new();
    public string? Error { get; set; }
}
