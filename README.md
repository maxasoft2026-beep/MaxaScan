# MaxaScan

**English** · [Български](#български)

Free, open-source disk space viewer for Windows. See what fills your drives, your network drives and your servers, find the big and old files, and get a warning before the space runs out.

- **License:** MIT · **Publisher:** MaxaSoft · signed with a Certum Open Source Code Signing certificate
- **Website:** https://maxasoft.app

## Features

- **Fast scan** – with administrator rights it reads the NTFS file table directly ($MFT) and then follows only the changes; without them, and for other drives, an ordinary scan.
- **Three views** – tiles, “sun” and a sorted list.
- **Network drives** – mapped drives are listed in a section of their own and can be scanned like the others.
- **Servers** – install MaxaScan on another computer in “Server” or “Both” mode, pair once with a 4-digit code and see its drives and warnings from your computer.
- **Low space warnings** with your own threshold, and a forecast of when a drive will be full.
- **Search** by name, type, size, date, folder and owner; optionally in your own words with an AI of your choice (your own key; free ones are available).
- **What is this?** – click a tile: what it is, how risky it is to remove and the right way to do it – empty the recycle bin, open Windows Disk Cleanup for the previous Windows, open Installed apps for a program and so on.
- **Help me free some space** – everything that can go, the safest first: recycle bins, old temporary files, update and browser caches, crash dumps, the previous Windows, the hibernation file. It shows how much was really freed. Also on a paired server.
- **Protection** – a warning that fits the risk before anything is removed; what Windows needs cannot be deleted at all. The rules are fixed, not decided by an AI.
- **Who uses how much** – space per Windows user (after a fast scan).
- **Quarantine** – what you delete is moved aside first and can be put back for 30 days, then it is deleted for good; every deletion is written in a log.
- **Quiet automatic updates** – one small check a day; only a file signed by MaxaSoft is installed, with automatic return to the previous version if the new one does not start.
- **21 languages** – the installer suggests the language of Windows, and the language chosen there becomes the program's language.
- **Clean removal** – the uninstaller closes the program first and leaves nothing behind; it asks whether to delete the saved data and the quarantine too (a silent removal keeps them).
- **Light** – on a server the list of files waits on the disk while nobody looks at it, so the service needs only a few tens of MB of memory.

## Pairing with a server

1. On the other computer run the setup and choose **Server** or **Both**. At the end it shows its address and a 4-digit code (a new one later: **Pairing code for a laptop**, bottom left).
2. On your computer: **+ Add server**, type the address and the code, **Pair**.

## Privacy and security

- No telemetry and no account. The update check sends only the program's name and version.
- AI search is off until you enter a key. Then your question goes to the AI you chose; when you ask about a folder, also its path and the names, sizes and dates in it. File contents are never sent.
- Pairing: TLS 1.2/1.3 with a certificate on each side; each side accepts only the other's certificate. The code is valid 3 days, for one computer, and is closed after 5 wrong tries. Connections are accepted only from private, VPN and link-local addresses (port 47830).
- Known limit: the code is short. A computer that pretends to be the server at the very moment of pairing could guess it. Pair on a network you trust.
- A paired computer can see the file names on the server and move files to its quarantine, empty that quarantine, and clean the places listed in “Help me free some space” (also the recycle bins of everybody there) for good. The server checks every request itself and refuses anything else. Pair only computers you trust.

## How it is built

- `src/MaxaScan.Core` – scanning, index, search, quarantine, cleaning and its rules (`Cleanup/Advisor.cs`), warnings, pairing, updates.
- `src/MaxaScan.App` – the window (WPF). `src/MaxaScan.Service` – the Windows service.
- `installer/MaxaScan.iss` – the setup; `build.ps1` – tests and setup (.NET 10 SDK, Inno Setup 6 or 7).
- `tools/proveri-mft.ps1` – compares the fast scan with the ordinary one (administrator).

---

## Български

Безплатна програма с отворен код, която показва какво заема мястото на дисковете, мрежовите устройства и сървърите ви, намира големите и старите файлове и предупреждава, преди мястото да свърши.

- **Лиценз:** MIT · **Издател:** MaxaSoft · подписана със сертификат Certum Open Source Code Signing
- **Сайт:** https://maxasoft.app

## Възможности

- **Бързо сканиране** – с администраторски права чете направо файловата таблица на NTFS ($MFT) и после следи само промените; без тях и за другите дискове – обикновено сканиране.
- **Три изгледа** – плочки, „слънце“ и подреден списък.
- **Мрежови устройства** – мапнатите устройства са в отделен раздел и се сканират като останалите.
- **Сървъри** – инсталирайте MaxaScan на друг компютър в режим „Сървър“ или „И двете“, сдвоете го веднъж с код от 4 цифри и виждайте дисковете и предупрежденията му от своя компютър.
- **Предупреждения за малко място** с ваш праг и прогноза кога дискът ще се напълни.
- **Търсене** по име, тип, размер, дата, папка и собственик; по желание и с ваши думи чрез избран от вас ИИ (с ваш ключ; има и безплатни).
- **Какво е това?** – щракнете върху плочка: какво е, колко е рисковано да се махне и кой е правилният начин – изпразване на кошчето, почистването на Windows за предишния Windows, „Инсталирани приложения“ за програма и т.н.
- **Помогни ми да освободя място** – всичко, което може да се махне, от най-безопасното: кошчета, стари временни файлове, кеш на обновленията и браузърите, записи от сривове, предишният Windows, файлът за хибернация. Показва колко наистина е освободено. Работи и за сдвоен сървър.
- **Защита** – предупреждение според риска, преди да се махне каквото и да е; нужното на Windows изобщо не може да се изтрие. Правилата са постоянни, не ги решава ИИ.
- **Кой колко заема** – място по потребители на Windows (след бързо сканиране).
- **Карантина** – изтритото първо се премества встрани и може да се върне до 30 дни, после се изтрива окончателно; всяко изтриване се записва в дневник.
- **Тихо автоматично обновяване** – една малка проверка на ден; инсталира се само файл, подписан от MaxaSoft, с автоматично връщане към предишната версия, ако новата не тръгне.
- **21 езика** – инсталаторът предлага езика на Windows, а избраният там език става езикът на програмата.
- **Чисто махане** – деинсталаторът първо затваря програмата и не оставя нищо след себе си; пита дали да изтрие и запазените данни и карантината (при тихо махане те остават).

## Сдвояване със сървър

1. На другия компютър пуснете инсталацията и изберете **Сървър** или **И двете**. Накрая се показват адресът му и код от 4 цифри (нов код по-късно: **Код за сдвояване на лаптоп**, долу вляво).
2. На своя компютър: **+ Добави сървър**, въведете адреса и кода, **Сдвои**.

## Поверителност и сигурност

- Без телеметрия и без регистрация. При проверката за обновление се изпращат само името и версията на програмата.
- Търсенето с ИИ е изключено, докато не въведете ключ. След това въпросът отива при избрания ИИ, а при въпрос за папка – и пътят ѝ, имената, размерите и датите в нея. Съдържанието на файловете не се изпраща никога.
- Сдвояване: TLS 1.2/1.3 със сертификат на всяка страна; всяка приема само сертификата на другата. Кодът важи 3 дни, за един компютър, и се затваря след 5 грешни опита. Приемат се връзки само от частни, VPN и локални адреси (порт 47830).
- Известно ограничение: кодът е кратък. Компютър, който се представи за сървъра точно в момента на сдвояването, би могъл да го познае. Сдвоявайте в мрежа, на която имате доверие.
- Сдвоеният компютър вижда имената на файловете на сървъра и може да мести файлове в карантината му, да я изпразва и да чисти окончателно местата от „Помогни ми да освободя място“ (и кошчетата на всички там). Сървърът сам проверява всяка заявка и отказва всичко друго. Сдвоявайте само компютри, на които имате доверие.
