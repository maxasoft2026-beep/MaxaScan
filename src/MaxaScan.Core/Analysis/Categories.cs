namespace MaxaScan.Core.Analysis;

/// <summary>File types by extension, for the colours of the tiles and „Типове файлове“.</summary>
public static class Categories
{
    public const int Other = 0, Documents = 1, Images = 2, Video = 3, Audio = 4, Archives = 5,
        Installers = 6, Databases = 7, System = 8, Code = 9, Folder = 10;

    public const int Count = 10;

    private static readonly Dictionary<string, int> ByExtension = new(StringComparer.OrdinalIgnoreCase);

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
    }

    public static int Of(string name, bool isDir)
    {
        if (isDir) return Folder;
        var dot = name.LastIndexOf('.');
        if (dot < 0 || dot == name.Length - 1) return Other;
        return ByExtension.TryGetValue(name[(dot + 1)..], out var c) ? c : Other;
    }

    public static string Name(int category, bool bg) => category switch
    {
        Documents => bg ? "Документи" : "Documents",
        Images => bg ? "Снимки" : "Images",
        Video => bg ? "Видео" : "Video",
        Audio => bg ? "Звук" : "Audio",
        Archives => bg ? "Архиви / бекъпи" : "Archives / backups",
        Installers => bg ? "Програми и инсталатори" : "Programs and installers",
        Databases => bg ? "Бази данни" : "Databases",
        System => bg ? "Система и временни" : "System and temporary",
        Code => bg ? "Код" : "Code",
        Folder => bg ? "Папка" : "Folder",
        _ => bg ? "Други" : "Other",
    };
}
