# Встановлення KeepassTerminal

## Що потрібно

- Windows 10 (1809+) або Windows 11.
- KeePass 2.62 (звичайна версія з інсталятором або портативна).
- Microsoft Edge WebView2 Runtime. У Windows 11 він уже є. Для Windows 10 його можна завантажити з сайту Microsoft, варіант «Evergreen Bootstrapper».

## Встановлення

1. **Закрийте KeePass.** Він має бути повністю закритий, зокрема й значок біля годинника.
2. **Знайдіть теку плагіна.** Це `KeepassTerminal` з архіву або з `dist\KeepassTerminal\` після `build.cmd`. Усередині мають бути `KeepassTerminal.dll`, `Renci.SshNet.dll`, теки `web` і `runtimes` та інші файли.
3. **Скопіюйте всю теку `KeepassTerminal`** у `Plugins` поряд з `KeePass.exe`:
   - звичайна установка: `C:\Program Files\KeePass Password Safe 2\Plugins\`;
   - портативна версія: `<тека KeePass>\Plugins\`.

   Має вийти `...\Plugins\KeepassTerminal\KeepassTerminal.dll`. Копіювати треба теку цілком, не лише `.dll`: без `web`, `runtimes` і бібліотек плагін не запуститься.
   Для `Program Files` Windows попросить права адміністратора; це нормально.
4. **Розблокуйте файли, якщо тека прийшла архівом з інтернету.** Відкрийте PowerShell і виконайте:
   ```powershell
   Get-ChildItem "C:\Program Files\KeePass Password Safe 2\Plugins\KeepassTerminal" -Recurse | Unblock-File
   ```
   Інакше .NET може відмовитися їх завантажувати.
5. **Запустіть KeePass і перевірте:** `Інструменти → Плагіни` — у списку є **KeepassTerminal**; у меню `Інструменти` з'явився пункт **«Термінал»**.

## Перше підключення

1. У записі KeePass заповніть:
   - **URL:** `192.168.88.1`, `192.168.88.1:2222` або `ssh://host:port`;
   - **Ім'я користувача** і **Пароль**.
2. Клацніть по запису правою кнопкою й виберіть **«Підключитися по SSH»**. Сесія додасться в сайдбар вікна плагіна.
   Назва, адреса й папка сесії завжди беруться із запису: назва, URL і група. Щоб змінити сесію, змініть запис у KeePass.
3. Під час першого підключення до хоста з'явиться відбиток ключа сервера. Звірте його (на MikroTik: `/ip ssh print`, на Linux: `ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub`) і натисніть «Так».

## Оновлення

Закрийте KeePass, замініть теку `Plugins\KeepassTerminal` новою і запустіть KeePass.
Сесії та відомі ключі хостів лежать в `%APPDATA%\KeePass\KeepassTerminal\`, тож оновлення їх не зачіпає.

## Видалення

1. Закрийте KeePass і видаліть теку `Plugins\KeepassTerminal`.
2. Щоб прибрати й дані плагіна, видаліть `%APPDATA%\KeePass\KeepassTerminal\`.

## Якщо не працює

| Симптом | Що зробити |
|---|---|
| Плагіна немає в списку | Перевірте шлях `Plugins\KeepassTerminal\KeepassTerminal.dll` і розблокуйте файли (крок 4) |
| Вкладка показує «Не вдалося запустити WebView2» | Встановіть WebView2 Runtime; перевірте, що поряд із плагіном є тека `runtimes` |
| «Ключ хоста змінився», з'єднання заблоковано | Якщо ключ на сервері справді змінили, видаліть рядок хоста в `%APPDATA%\KeePass\KeepassTerminal\known_hosts.json` |
| Перетягування файлів не працює | KeePass запущено від адміністратора; запустіть його звичайно |
