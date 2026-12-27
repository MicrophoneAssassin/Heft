using System.Collections.Frozen;

namespace Heft.Core;

public enum Category : byte { Video, Archive, Image, Audio, Document, Code, App, GameData, Other }

public static class Categories
{
    public static readonly string[] Names =
        ["Video", "Archives", "Images", "Audio", "Documents", "Code", "Apps & system", "Data & games", "Other"];

    static readonly FrozenDictionary<string, Category> Map = Build();

    public static Category Of(string ext) => Map.TryGetValue(ext, out var c) ? c : Category.Other;

    static FrozenDictionary<string, Category> Build()
    {
        var d = new Dictionary<string, Category>();
        void Add(Category c, string list) { foreach (var e in list.Split(' ')) d[e] = c; }
        Add(Category.Video, "mp4 mkv avi mov wmv flv webm m4v mpg mpeg mts m2ts vob 3gp ogv mxf braw r3d bik bk2 usm");
        Add(Category.Archive, "zip rar 7z gz tar bz2 xz zst tgz cab iso img vhd vhdx vmdk vdi qcow2 wim esd msix appx msixbundle appxbundle nupkg whl jar apk ipa dmg deb rpm bak tpz mpi mrpack z sy_");
        Add(Category.Image, "jpg jpeg png gif bmp tif tiff webp heic heif avif svg ico psd psb ai raw cr2 cr3 nef arw dng orf rw2 raf xcf kra clip exr hdr tga dds");
        Add(Category.Audio, "mp3 wav flac aac ogg m4a wma opus aif aiff mid midi wem fsb bnk als flp xwb");
        Add(Category.Document, "pdf doc docx xls xlsx ppt pptx txt rtf odt ods odp epub mobi azw3 md csv tsv one pst ost eml msg pages numbers key indd log");
        Add(Category.Code, "c h cpp hpp cc cs java kt py pyc pyi js mjs cjs ts tsx jsx html htm css scss json jsonl xml yaml yml toml sql sh ps1 bat cmd go rs rb php swift lua ipynb map o obj pdb lib a gradle vue inl class jmod wasm cmake zig vim pm");
        Add(Category.App, "exe dll sys msi msp ocx drv cpl scr mui efi ttf otf ttc fon cat inf mum manifest winmd node so dylib pyd nls lnk etl evtx dmp pf asar mun pri vdm elf jsa mo chm sdb");
        Add(Category.GameData, "pak vpk uasset ubulk ucas utoc umap assets ress resource bundle unity3d rpf ba2 bsa esm esp forge wad bsp gcf ncf arc big cas toc pck gguf safetensors ckpt pt pth onnx bin dat db sqlite sqlite3 mdf ldf ldb parquet npy npz h5 blend fbx cache pack idx chd cue cso rvz wbfs wua wud wux nsp xci gcm nds 3ds cia gba gbc nes sfc z64 n64 v64 pbp gdi cdi mca sav save fos mpq xnb rws nvph dxcache tflite bf16 body dblite edb");
        return d.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
}
