using System.Globalization;

namespace MaxaScan.App;

/// <summary>Texts in English and Bulgarian. English is the default; the setup's language becomes the program's.</summary>
public static class Loc
{
    public static string Language { get; private set; } = "en";
    public static bool Bg => Language == "bg";

    public static void Set(string language) => Language = language == "bg" ? "bg" : "en";

    public static string T(string key) => Texts.TryGetValue(key, out var t) ? (Bg ? t.Bg : t.En) : key;
    public static string F(string key, params object[] args) => string.Format(T(key), args);

    public static CultureInfo Culture => Bg ? CultureInfo.GetCultureInfo("bg-BG") : CultureInfo.GetCultureInfo("en-GB");

    public static string Size(long bytes)
    {
        string[] units = Bg ? ["B", "KB", "MB", "GB", "TB", "PB"] : ["B", "KB", "MB", "GB", "TB", "PB"];
        double v = Math.Abs(bytes);
        var u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        var sign = bytes < 0 ? "-" : "";
        return sign + (u == 0 ? v.ToString("0", Culture) : v.ToString(v >= 100 ? "0" : v >= 10 ? "0.#" : "0.##", Culture)) + " " + units[u];
    }

    public static string Date(DateTime utc) => utc == DateTime.MinValue ? "" : utc.ToLocalTime().ToString(Bg ? "dd.MM.yyyy HH:mm" : "dd MMM yyyy HH:mm", Culture);

    public static string Ago(DateTime utc)
    {
        var d = DateTime.UtcNow - utc;
        if (d.TotalMinutes < 1) return T("JustNow");
        if (d.TotalMinutes < 60) return F("MinAgo", (int)d.TotalMinutes);
        if (d.TotalHours < 24) return F("HoursAgo", (int)d.TotalHours);
        return F("DaysAgo", (int)d.TotalDays);
    }

    private static readonly Dictionary<string, (string En, string Bg)> Texts = new()
    {
        ["ThisComputer"] = ("THIS COMPUTER", "ТОЗИ КОМПЮТЪР"),
        ["Servers"] = ("SERVERS (AGENT)", "СЪРВЪРИ (АГЕНТ)"),
        ["NetworkDrives"] = ("NETWORK DRIVES", "МРЕЖОВИ УСТРОЙСТВА"),
        ["NetChecking"] = ("Checking the connection…", "Проверява се връзката…"),
        ["NetOffline"] = ("No connection", "Няма връзка"),
        ["NetOfflineText"] = ("Drive {0} does not answer now ({1}). Is the server on, and are you in the same network or VPN?", "Устройство {0} не отговаря в момента ({1}). Включен ли е сървърът и в същата мрежа или VPN ли сте?"),
        ["NetNotScanned"] = ("Not scanned yet – press „Scan“. A network drive is read folder by folder over the network, so a big one takes a while. If MaxaScan is installed on the server itself, „+ Add server“ is much faster.", "Още не е сканирано – натиснете „Сканирай“. Мрежовото устройство се чете папка по папка през мрежата и голямо устройство отнема време. Ако MaxaScan е инсталирана на самия сървър, „+ Добави сървър“ е много по-бързо."),
        ["NetNoHidden"] = ("Not known for a network drive – it can be seen only on the server itself.", "За мрежово устройство не се вижда – само на самия сървър."),
        ["NetOwners"] = ("For a network drive the owners are not known from here. Install MaxaScan on the server itself and connect with „+ Add server“.", "За мрежово устройство собствениците не се виждат оттук. Инсталирайте MaxaScan на самия сървър и се свържете с „+ Добави сървър“."),
        ["DeleteNetwork"] = ("This is a network drive: the files disappear for everybody who uses it.", "Това е мрежово устройство: файловете изчезват за всички, които го ползват."),
        ["AddServer"] = ("+ Add server", "+ Добави сървър"),
        ["Scan"] = ("Scan", "Сканирай"),
        ["Grew"] = ("What grew", "Какво порасна"),
        ["Owners"] = ("Who uses how much", "Кой колко заема"),
        ["Clean"] = ("Clean up", "Почисти"),
        ["Quarantine"] = ("Quarantine", "Карантина"),
        ["Tiles"] = ("Tiles", "Плочки"),
        ["Sun"] = ("Sunburst", "Слънце"),
        ["List"] = ("List", "Списък"),
        ["SearchHint"] = ("Search files…", "Търси файл…"),
        ["Settings"] = ("Settings", "Настройки"),
        ["Used"] = ("{0}% used", "{0}% зает"),
        ["FreeOf"] = ("{0}% used · {1} free", "{0}% зает · свободни {1}"),
        ["UsedOf"] = ("{0} used of {1}", "{0} заети от {1}"),
        ["GrewSince"] = ("GREW SINCE YESTERDAY", "ПОРАСНА ОТ ВЧЕРА"),
        ["GrewNone"] = ("Nothing to compare yet – tomorrow it will show what grew.", "Още няма с какво да се сравни – утре ще се види какво е пораснало."),
        ["GrewTotal"] = ("Total since {0}", "Общо от {0}"),
        ["FileTypes"] = ("FILE TYPES", "ТИПОВЕ ФАЙЛОВЕ"),
        ["CanFree"] = ("Can be freed", "Може да се освободи"),
        ["CanFreeText"] = ("Recycle bins, temporary files, update cache and old installers.", "Кошчета, временни файлове, кеш на обновленията и стари инсталатори."),
        ["LastScan"] = ("Last scan: {0} · {1}", "Последно сканиране: {0} · {1}"),
        ["NotScanned"] = ("Not scanned yet – press „Scan“.", "Още не е сканиран – натиснете „Сканирай“."),
        ["Scanning"] = ("Scanning… {0}%", "Сканиране… {0}%"),
        ["MethodMft"] = ("fast scan (MFT) + change journal", "бързо сканиране (MFT) + дневник на промените"),
        ["MethodWalk"] = ("ordinary scan", "обикновено сканиране"),
        ["Quiet"] = ("quiet, low priority", "тихо, нисък приоритет"),
        ["ScanTook"] = ("{0:N0} files in {1:0.#} s", "{0:N0} файла за {1:0.#} s"),
        ["JustNow"] = ("just now", "току-що"),
        ["MinAgo"] = ("{0} min ago", "преди {0} мин"),
        ["HoursAgo"] = ("{0} h ago", "преди {0} ч"),
        ["DaysAgo"] = ("{0} days ago", "преди {0} дни"),
        ["Threshold"] = ("Warning threshold: {0}% free", "Праг за предупреждение: {0}% свободно"),
        ["AgentOk"] = ("Agent on {0}: connected", "Агент на {0}: свързан"),
        ["AgentDown"] = ("Agent on {0}: no connection", "Агент на {0}: няма връзка"),
        ["NoAdmin"] = ("Ordinary scan (no administrator rights). The fast scan reads the whole drive in seconds.", "Обикновено сканиране (без администраторски права). Бързото сканиране чете целия диск за секунди."),
        ["RunAsAdmin"] = ("Fast scan (administrator)", "Бързо сканиране (админ)"),
        ["OpenFolder"] = ("Open the folder", "Отвори папката"),
        ["OpenFile"] = ("Open the file", "Отвори файла"),
        ["CopyPath"] = ("Copy the path", "Копирай пътя"),
        ["ZoomIn"] = ("Open inside", "Влез вътре"),
        ["Delete"] = ("Delete (quarantine 30 days)…", "Изтрий (карантина 30 дни)…"),
        ["Back"] = ("Back", "Назад"),
        ["Files"] = ("{0:N0} files", "{0:N0} файла"),
        ["Other"] = ("{0} smaller items", "{0} по-малки"),
        ["ColName"] = ("Name", "Име"),
        ["ColSize"] = ("Size", "Размер"),
        ["ColShare"] = ("Share", "Дял"),
        ["ColFiles"] = ("Files", "Файлове"),
        ["ColModified"] = ("Modified", "Променен"),
        ["ColPath"] = ("Path", "Път"),
        ["ColOwner"] = ("Owner", "Собственик"),
        ["ColType"] = ("Type", "Тип"),
        ["Close"] = ("Close", "Затвори"),
        ["Cancel"] = ("Cancel", "Отказ"),
        ["Save"] = ("Save", "Запази"),
        ["Ok"] = ("OK", "OK"),
        ["Yes"] = ("Yes", "Да"),
        ["No"] = ("No", "Не"),
        // Delete
        ["DeleteTitle"] = ("Delete", "Изтриване"),
        ["DeleteAsk"] = ("Move to quarantine?\n\n{0}\n\n{1} – kept {2} days and can be put back with one click.", "Да се премести в карантина?\n\n{0}\n\n{1} – пази се {2} дни и се връща с едно натискане."),
        ["DeleteCloud"] = ("Attention: this is in a folder synchronised with {0}. Deleting it here deletes it in the cloud and on every computer that synchronises it.", "Внимание: това е в папка, синхронизирана с {0}. Изтриването тук го изтрива и в облака, и на всеки компютър, който се синхронизира с нея."),
        ["DeleteDone"] = ("Moved to quarantine: {0}. Failed: {1}.", "Преместени в карантина: {0}. Неуспешни: {1}."),
        ["DeleteFailed"] = ("Could not delete:\n{0}", "Не можа да се изтрие:\n{0}"),
        // Quarantine
        ["QuarantineTitle"] = ("Quarantine and delete log", "Карантина и дневник на изтриванията"),
        ["Restore"] = ("Put back", "Върни"),
        ["Expires"] = ("Deleted for good on", "Изтрива се окончателно на"),
        ["DeletedBy"] = ("Deleted by", "Изтрил"),
        ["DeletedOn"] = ("Deleted on", "Изтрито на"),
        ["Log"] = ("DELETE LOG", "ДНЕВНИК НА ИЗТРИВАНИЯТА"),
        ["QEmpty"] = ("The quarantine is empty.", "Карантината е празна."),
        ["Restored"] = ("Put back: {0}", "Върнато: {0}"),
        ["Act_quarantine"] = ("to quarantine", "в карантина"),
        ["Act_restore"] = ("put back", "върнато"),
        ["Act_purge"] = ("deleted for good", "изтрито окончателно"),
        // Search
        ["SearchTitle"] = ("Search", "Търсене"),
        ["SearchName"] = ("Name contains (or *.pdf)", "Името съдържа (или *.pdf)"),
        ["SearchExt"] = ("Extensions (pdf, mp4 …)", "Разширения (pdf, mp4 …)"),
        ["SearchMin"] = ("Bigger than (MB)", "По-голям от (MB)"),
        ["SearchOlder"] = ("Not changed for (days)", "Непроменян от (дни)"),
        ["SearchNewer"] = ("Changed in the last (days)", "Променян през последните (дни)"),
        ["SearchFolder"] = ("Path contains", "Пътят съдържа"),
        ["SearchOwner"] = ("Owner", "Собственик"),
        ["SearchType"] = ("Type", "Тип"),
        ["SearchAll"] = ("all", "всички"),
        ["SearchGo"] = ("Search", "Търси"),
        ["SearchAi"] = ("Ask in words (AI)", "Попитай с думи (AI)"),
        ["SearchAiHint"] = ("e.g. „videos bigger than 1 GB from last year“", "напр. „видеа над 1 GB от миналата година“"),
        ["SearchAiNoKey"] = ("AI search needs a key for {0} – add it in Settings (or choose another AI there). The filters work without it.", "За AI търсене е нужен ключ за {0} – въведете го в Настройки (или изберете там друг ИИ). Филтрите работят и без него."),
        ["SearchAiSent"] = ("The AI gets your question and, for a folder, its path, sizes, dates and the names in it – never the contents of files.", "Към ИИ се праща въпросът, а за папка – пътят, размерите, датите и имената в нея; никога съдържанието на файловете."),
        ["SearchCount"] = ("{0} found · {1}", "Намерени {0} · {1}"),
        ["SearchNotScanned"] = ("Scan the drive first.", "Първо сканирайте диска."),
        ["Folders"] = ("Files and folders", "Файлове и папки"),
        ["OnlyFiles"] = ("Only files", "Само файлове"),
        ["OnlyFolders"] = ("Only folders", "Само папки"),
        // Owners
        ["OwnersTitle"] = ("Who uses how much", "Кой колко заема"),
        ["OwnersNeedMft"] = ("Owners are known after a fast scan (administrator, NTFS).", "Собствениците се виждат след бързо сканиране (администратор, NTFS)."),
        ["ShowFiles"] = ("Show the files", "Покажи файловете"),
        // Hidden space
        ["CleanTitle"] = ("Hidden space and what can be freed", "Скритото място и какво може да се освободи"),
        ["Hid_recycle"] = ("Recycle bins of all users", "Кошчетата на всички потребители"),
        ["Hid_shadow"] = ("Shadow copies (system restore points)", "Сенчести копия (точки за възстановяване)"),
        ["Hid_wucache"] = ("Windows Update cache", "Кеш на Windows Update"),
        ["Hid_hiberfil"] = ("Hibernation file (hiberfil.sys)", "Файл за хибернация (hiberfil.sys)"),
        ["Hid_pagefile"] = ("Page file (pagefile.sys)", "Файл за виртуална памет (pagefile.sys)"),
        ["Hid_swapfile"] = ("Swap file (swapfile.sys)", "Файл за размяна (swapfile.sys)"),
        ["Hid_temp"] = ("Temporary files", "Временни файлове"),
        ["Hid_installers"] = ("Windows Installer cache", "Кеш на инсталаторите на Windows"),
        ["CleanNote"] = ("Measured only – nothing is deleted here. Open a folder to see what is in it; delete through the tiles (quarantine).", "Само измерено – тук нищо не се изтрива. Отворете папката, за да видите какво има; изтривайте през плочките (с карантина)."),
        // Servers
        ["AddServerTitle"] = ("Add a server", "Добави сървър"),
        ["AddServerWhat"] = ("See and watch the drives of another computer or server from here. MaxaScan must be installed on that computer too – the code comes from there.", "Вижте и следете оттук дисковете на друг компютър или сървър. MaxaScan трябва да е инсталирана и на него – кодът се взима оттам."),
        ["AddServerStep1"] = ("1. On the other computer: run the MaxaScan setup and choose „Server“ or „Both“.", "1. На другия компютър: пуснете инсталацията на MaxaScan и изберете „Сървър“ или „И двете“."),
        ["AddServerStep2"] = ("2. At the end it shows its address and a 4-digit code. For a new code later: open MaxaScan there and press „Pairing code for a laptop“ (bottom left).", "2. Накрая там се показват адресът му и код от 4 цифри. За нов код по-късно: отворете MaxaScan на него и натиснете „Код за сдвояване на лаптоп“ (долу вляво)."),
        ["AddServerStep3"] = ("3. Type the address and the code here. It is done once; one code is for one laptop and is valid 3 days.", "3. Въведете адреса и кода тук. Прави се само веднъж; един код е за един лаптоп и важи 3 дни."),
        ["ModeHowServer"] = ("To let other computers see this one: run the MaxaScan setup again and choose „Both“.", "За да виждат този компютър от други: пуснете инсталацията на MaxaScan отново и изберете „И двете“."),
        ["ServerAddress"] = ("Address of the other computer (name or IP, e.g. 192.168.1.10)", "Адрес на другия компютър (име или IP, напр. 192.168.1.10)"),
        ["ServerCode"] = ("Code from the other computer (4 digits)", "Код от другия компютър (4 цифри)"),
        ["Port"] = ("Port", "Порт"),
        ["Pair"] = ("Pair", "Сдвои"),
        ["Pairing"] = ("Pairing…", "Сдвояване…"),
        ["Paired"] = ("Paired with {0}.", "Сдвоен с {0}."),
        ["PairFailed"] = ("Pairing failed: {0}", "Сдвояването не успя: {0}"),
        ["Err_no-code"] = ("pairing is not open on the server – make a new code there.", "на сървъра няма отворен код – направете нов код там."),
        ["Err_wrong-code"] = ("wrong code.", "грешен код."),
        ["Err_code-closed"] = ("wrong code too many times – make a new code on the server.", "грешен код твърде много пъти – направете нов код на сървъра."),
        ["Err_bad-code-format"] = ("the code has 4 digits, e.g. 4821.", "кодът е 4 цифри, напр. 4821."),
        ["Err_not-paired"] = ("this laptop is not paired with the server (any more). Remove the server and pair again.", "този лаптоп не е (вече) сдвоен със сървъра. Махнете сървъра и го сдвоете отново."),
        ["Err_other-certificate"] = ("the server shows a different certificate than at pairing. If MaxaScan was reinstalled there, remove the server and pair again.", "сървърът показва друг сертификат от този при сдвояването. Ако MaxaScan е преинсталиран там, махнете сървъра и го сдвоете отново."),
        ["Err_server-proof"] = ("the server could not prove it knows the code. Nothing was saved.", "сървърът не доказа, че знае кода. Нищо не е записано."),
        ["Err_timeout"] = ("no answer. Is the server on, and are you in the same network or VPN?", "няма отговор. Включен ли е сървърът и в същата мрежа или VPN ли сте?"),
        ["RemoveServer"] = ("Remove this server", "Махни този сървър"),
        ["RemoveServerAsk"] = ("Remove {0} from this laptop? The server keeps scanning; you can pair again with a new code.", "Да махна ли {0} от този лаптоп? Сървърът продължава да сканира; може да се сдвоите отново с нов код."),
        ["VersionDiff"] = ("version {0} (this laptop: {1}) – it updates itself", "версия {0} (лаптопът: {1}) – обновява се сам"),
        // Settings
        ["SettingsTitle"] = ("Settings", "Настройки"),
        ["Language"] = ("Language", "Език"),
        ["ThresholdLabel"] = ("Warn when free space is under (%)", "Предупреждавай, когато свободното място е под (%)"),
        ["ThresholdServer"] = ("Threshold on the server {0} (%)", "Праг на сървъра {0} (%)"),
        ["GeminiKey"] = ("Gemini key (free, from aistudio.google.com) – for AI search", "Ключ за Gemini (безплатен, от aistudio.google.com) – за AI търсене"),
        ["GeminiModel"] = ("Gemini model", "Модел на Gemini"),
        ["AiFree"] = (" – free key", " – безплатен ключ"),
        ["AiPaid"] = (" – paid key", " – платен ключ"),
        ["AiLocal"] = (" – free, no key", " – безплатно, без ключ"),
        ["AiHowTo"] = ("How to get a key:", "Как се взема ключ:"),
        ["AiOllamaOff"] = ("Ollama does not answer on this computer – is it installed and running?", "Ollama не отговаря на този компютър – инсталирана и пусната ли е?"),
        ["HelpTitle"] = ("How it works", "Как се работи"),
        ["HelpOpen"] = ("Show the instructions ▸", "Покажи инструкциите ▸"),
        ["HelpText"] = (
            "SCAN. Choose a drive on the left and press „Scan“. Without administrator rights the ordinary scan reads every folder (a few seconds to a minute). „Fast scan (admin)“ reads the whole drive in seconds; Windows asks for permission once. After that the program follows the changes by itself.\n\n" +
            "VIEWS. „Tiles“: each rectangle is a folder or file, the bigger it is, the more space it takes; double-click to go inside, the arrow ← goes back. „Sun“: the same as rings. „List“: sorted by size. Hold the mouse on a tile to see its path and size. Right-click: go inside, open in Explorer, open the file, copy the path, delete.\n\n" +
            "WHAT GREW. Shows which folders grew since yesterday (the program keeps a picture of the drive every day). „Who uses how much“ – space per Windows user. „Clean up“ – recycle bins, temporary files, update caches and old installers that can go.\n\n" +
            "DELETE AND QUARANTINE. Nothing is deleted at once: deleted files go to quarantine for 30 days and can be restored from „Quarantine“. Files in Google Drive, OneDrive or Dropbox are deleted in the cloud and on the other computers too – the program warns before that.\n\n" +
            "GOOGLE DRIVE. Its drive (e.g. G:) is virtual. The program finds by itself where Google Drive keeps the files on this computer and shows them; „Scan“ there scans those places.\n\n" +
            "SEARCH. The magnifier: by name, type, size, date, owner. AI search: write a question in words (e.g. „videos over 1 GB from last year“); the chosen AI turns it into filters. Only the question is sent – never file names or contents.\n\n" +
            "WARNINGS. When a drive has less free space than the threshold below, a warning appears near the clock (also when the window is closed, if „Stays in the tray“ is on).\n\n" +
            "NETWORK DRIVES. Mapped drives (e.g. Z:) are in their own section on the left. They are scanned folder by folder over the network. A drive without a connection stays in the list and says so.\n\n" +
            "SERVER. On a computer installed as „Server“ or „Both“ the service scans its drives by itself. On a laptop: „+ Add server“ → the server's address and the 4-digit pairing code (Settings → „Pairing code“ on the server). Works only in the local network or over VPN.\n\n" +
            "UPDATES. The program updates itself, silently, when it is not in use.",
            "СКАНИРАНЕ. Изберете диск вляво и натиснете „Сканирай“. Без администраторски права обикновеното сканиране чете всички папки (от няколко секунди до минута). „Бързо сканиране (админ)“ чете целия диск за секунди; Windows пита за разрешение веднъж. След това програмата сама следи промените.\n\n" +
            "ИЗГЛЕДИ. „Плочки“: всеки правоъгълник е папка или файл – колкото е по-голям, толкова повече място заема; двоен клик влиза вътре, стрелката ← връща назад. „Слънце“: същото в кръгове. „Списък“: подредено по размер. Задръжте мишката върху плочка, за да видите пътя и размера. Десен клик: влез вътре, отвори в Explorer, отвори файла, копирай пътя, изтрий.\n\n" +
            "КАКВО ПОРАСНА. Показва кои папки са пораснали от вчера (програмата пази снимка на диска всеки ден). „Кой колко заема“ – място по потребители на Windows. „Почисти“ – кошчета, временни файлове, кеш на обновленията и стари инсталатори, които могат да се махнат.\n\n" +
            "ТРИЕНЕ И КАРАНТИНА. Нищо не се трие веднага: изтритите файлове отиват в карантина за 30 дни и се връщат от „Карантина“. Файловете в Google Drive, OneDrive или Dropbox се трият и в облака, и на другите компютри – програмата предупреждава преди това.\n\n" +
            "GOOGLE DRIVE. Дискът му (напр. G:) е виртуален. Програмата сама открива къде Google Drive пази файловете на този компютър и ги показва; „Сканирай“ там сканира тези места.\n\n" +
            "ТЪРСЕНЕ. Лупата: по име, вид, размер, дата, собственик. AI търсене: напишете въпрос с думи (напр. „видеа над 1 GB от миналата година“); избраният ИИ го превръща във филтри. Праща се само въпросът – никога имена или съдържание на файлове.\n\n" +
            "ПРЕДУПРЕЖДЕНИЯ. Когато на диск остане по-малко свободно място от прага отдолу, до часовника излиза предупреждение (и при затворен прозорец, ако е включено „Остава в лентата до часовника“).\n\n" +
            "МРЕЖОВИ УСТРОЙСТВА. Мапнатите устройства (напр. Z:) са в отделен раздел вляво. Сканират се папка по папка през мрежата. Устройство без връзка остава в списъка и това се вижда.\n\n" +
            "СЪРВЪР. На компютър, инсталиран като „Сървър“ или „И двете“, услугата сама сканира дисковете му. На лаптопа: „+ Добави сървър“ → адресът на сървъра и 4-цифреният код за сдвояване (Настройки → „Код за сдвояване“ на сървъра). Работи само в местната мрежа или през VPN.\n\n" +
            "ОБНОВЯВАНЕ. Програмата се обновява сама, тихо, когато не се ползва."),
        ["PairCodeSide"] = ("Pairing code for a laptop", "Код за сдвояване на лаптоп"),
        ["AskAiHere"] = ("Search with AI here…", "Търсене с ИИ тук…"),
        ["PathNotFound"] = ("Not found in the scan: {0}", "Не е намерено в сканирането: {0}"),
        ["PathNotScanned"] = ("Drive {0} is not scanned yet – press „Scan“.", "Диск {0} още не е сканиран – натиснете „Сканирай“."),
        ["AiBusy"] = ("{0} is busy right now (too many users). Try again in a minute or choose another AI in Settings.", "{0} е претоварен в момента (твърде много потребители). Опитайте след минута или изберете друг ИИ в Настройки."),
        ["AiSection"] = ("AI search", "AI търсене"),
        ["AiWhich"] = ("Which AI turns questions into search filters", "Кой ИИ превръща въпросите във филтри за търсене"),
        ["AiKey"] = ("Key (your own, from {0})", "Ключ (ваш собствен, от {0})"),
        ["AiModel"] = ("Model (empty = the usual one)", "Модел (празно = обичайният)"),
        ["RunInTray"] = ("Keep running in the tray after closing (warnings keep coming)", "Остава в лентата до часовника след затваряне (предупрежденията продължават)"),
        ["StartWithWindows"] = ("Start with Windows", "Пускай се с Windows"),
        ["Mode"] = ("Mode on this computer", "Режим на този компютър"),
        ["ModeNormal"] = ("Normal (window)", "Обикновен (с прозорец)"),
        ["ModeServer"] = ("Server (background service)", "Сървър (фонова услуга)"),
        ["ModeBoth"] = ("Both", "И двете"),
        ["ModeChange"] = ("Change mode (administrator)", "Смени режима (администратор)"),
        ["ServerCodeShow"] = ("Pairing code for a laptop (administrator)", "Код за сдвояване на лаптоп (администратор)"),
        ["ServerCodeText"] = ("Pairing code: {0}\nAddresses of this computer: {1}\nPort: {2}\n\nType it on the laptop in „+ Add server“. Valid 3 days, for one laptop.", "Код за сдвояване: {0}\nАдреси на този компютър: {1}\nПорт: {2}\n\nВъведете го на лаптопа в „+ Добави сървър“. Важи 3 дни, за един лаптоп."),
        ["About"] = ("About", "Относно"),
        ["CheckUpdates"] = ("Check for updates", "Провери за обновление"),
        ["UpdateChecking"] = ("Looking for a new version…", "Търся нова версия…"),
        ["UpToDate"] = ("MaxaScan is up to date ({0}).", "MaxaScan е с последната версия ({0})."),
        ["UpdateFound"] = ("Version {0} is here. It is downloaded now and installed by itself when you close MaxaScan.", "Има версия {0}. Сваля се сега и се инсталира сама, когато затворите MaxaScan."),
        ["UpdateFailed"] = ("The site could not be reached. MaxaScan looks again by itself within a day.", "Сайтът не е достъпен. MaxaScan проверява сама отново до един ден."),
        ["UpdateNoService"] = ("There is a new version, but the MaxaScan service does not run. Restart the computer.", "Има нова версия, но услугата MaxaScan не работи. Рестартирайте компютъра."),
        ["AboutText"] = ("MaxaScan {0}\nUpdated: {1}\n© 2026 Maxa Soft", "MaxaScan {0}\nОбновена: {1}\n© 2026 Maxa Soft"),
        // Alerts
        ["LowSpaceTitle"] = ("{0}: little free space", "{0}: малко свободно място"),
        ["LowSpaceText"] = ("On {0} {1} are left ({2}%) – under the threshold of {3}%.", "На {0} остават {1} ({2}%) — под прага от {3}%."),
        ["Forecast"] = ("At this rate it is full in about {0} days.", "С това темпо ще се напълни след около {0} дни."),
        ["Growing"] = ("It grows by ~{0} a day.", "Расте с ~{0} на ден."),
        ["WhileOff"] = ("Received while the laptop was off · {0}", "Получено, докато лаптопът беше изключен · {0}"),
        ["ReceivedAt"] = ("{0}", "{0}"),
        ["Show"] = ("Show", "Покажи"),
        ["Later"] = ("Remind me later", "Напомни по-късно"),
        ["ForecastLine"] = ("Full in ~{0} days (+{1}/day)", "Пълен след ~{0} дни (+{1}/ден)"),
        ["TrayOpen"] = ("Open MaxaScan", "Отвори MaxaScan"),
        ["TrayExit"] = ("Exit", "Изход"),
        ["Error"] = ("Error", "Грешка"),
        ["CloudCard"] = ("{0} – files in the cloud", "{0} – файловете са в облака"),
        ["CloudCardMirror"] = ("{0} · files on {1}", "{0} · файловете са на {1}"),
        ["CloudPlaces"] = ("{0} is the virtual drive of {1}; the size it shows is your space in the cloud. On this computer {1} keeps files in these places (found by MaxaScan itself):", "{0} е виртуалният диск на {1}; размерът, който показва, е мястото ви в облака. На този компютър {1} пази файлове на тези места (MaxaScan ги откри сам):"),
        ["CloudMyDrive"] = ("{0} – My Drive", "{0} – Моят диск"),
        ["CloudOpenShort"] = ("Open", "Отвори"),
        ["CloudScanAll"] = ("Scan these places", "Сканирай тези места"),
        ["CloudRescanAll"] = ("Scan again", "Сканирай отново"),
        ["CloudScanning"] = ("Scanning…", "Сканира се…"),
        ["CloudMirror"] = ("{0} is the virtual drive of {1}. It holds only shortcuts; the size shown on it is your space in the cloud.\n\nYour {1} files are mirrored on this computer in {2} – that is where they take space.", "{0} е виртуалният диск на {1}. На него има само преки пътища; размерът, който показва, е мястото ви в облака.\n\nФайловете от {1} са огледално копирани на този компютър в {2} – там заемат място."),
        ["CloudStream"] = ("{0} is the virtual drive of {1}: the files are in the cloud and only a cache is on this computer. A scan shows their sizes in the cloud, not space on this disk.", "{0} е виртуалният диск на {1}: файловете са в облака, а на този компютър е само кешът. Сканирането показва размерите им в облака, не място на този диск."),
        ["CloudOpen"] = ("Open {0}", "Отвори {0}"),
        ["NoConnection"] = ("No connection to {0}: {1}", "Няма връзка с {0}: {1}"),
    };
}
