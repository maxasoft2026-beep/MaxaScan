namespace MaxaScan.Core.Analysis;

/// <summary>File types by extension, for the colours of the tiles and „Типове файлове“.</summary>
public static class Categories
{
    public const int Other = 0, Documents = 1, Images = 2, Video = 3, Audio = 4, Archives = 5,
        Installers = 6, Databases = 7, System = 8, Code = 9, Folder = 10;

    public const int Count = 10;

    private static readonly Dictionary<string, int> ByExtension = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> Lookup;

    static Categories()
    {
        void Add(int c, string list)
        {
            foreach (var e in list.Split(' ', StringSplitOptions.RemoveEmptyEntries)) ByExtension[e] = c;
        }
        Add(Documents, "pdf doc docx xls xlsx xlsm ppt pptx odt ods odp rtf txt csv md xml json html htm eml msg pst ost one vsd vsdx dbf");
        Add(Images, "jpg jpeg png gif bmp tif tiff webp heic raw cr2 nef dng psd svg ico");
        Add(Video, "mp4 mkv avi mov wmv flv webm m4v mpg mpeg ts m2ts 3gp h264 h265 dav asf vob");
        Add(Audio, "mp3 wav flac aac ogg wma m4a opus");
        Add(Archives, "zip rar 7z tar gz bz2 xz tgz bak vhd vhdx vmdk iso img wim tib tibx vbk vib qcow2 bkf");
        Add(Installers, "exe msi msp msu cab appx appxbundle msix msixbundle apk");
        Add(Databases, "mdf ldf ndf db sqlite sqlite3 accdb mdb frm ibd myd myi fdb gdb");
        Add(System, "dll sys tmp temp log etl dmp evtx cache pf dat ini lnk cat mui");
        Add(Code, "cs js ts py java c cpp h hpp go rs php rb sh ps1 bat cmd sql css scss vue jsx tsx");
        Lookup = ByExtension.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    public static int Of(string name, bool isDir) => Of(name.AsSpan(), isDir);

    public static int Of(ReadOnlySpan<char> name, bool isDir)
    {
        if (isDir) return Folder;
        var dot = name.LastIndexOf('.');
        if (dot < 0 || dot == name.Length - 1) return Other;
        return Lookup.TryGetValue(name[(dot + 1)..], out var c) ? c : Other;
    }

    /// <summary>The key of the category's name in the texts of the window ("Cat_Documents"…).</summary>
    public static string Key(int category) => category switch
    {
        Documents => "Documents", Images => "Images", Video => "Video", Audio => "Audio", Archives => "Archives", Installers => "Installers",
        Databases => "Databases", System => "System", Code => "Code", Folder => "Folder", _ => "Other",
    };
}
