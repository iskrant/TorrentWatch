# TorrentWatch — заметки для агента

C# (.NET 10, WinForms-трей, single-file self-contained). Подробности для пользователей — в `README.md`.

## Сборка и проверка

Нужен .NET SDK 10 (`dotnet` в PATH; если его нет — укажите полный путь).

```powershell
.\build.ps1 -Dotnet "C:\path\to\dotnet.exe"   # -> dist\TorrentWatch.exe + dist\amd64\KernelTraceControl.dll
.\installer\build-installer.ps1               # -> dist\TorrentWatch-Setup-<версия>.exe (NSIS 3.11 в _tools\nsis-3.11)
```

- **Не включать `EnableCompressionInSingleFile`**: сжатый бандл (~55 МБ) разворачивается в память
  и даёт RSS ~135 МБ вместо ~60 МБ. Несжатый single-file ~133 МБ, private ~15–20 МБ.
- **ETW в single-file требует `amd64\KernelTraceControl.dll` рядом с exe.** TraceEvent ищет его
  относительно рабочего каталога, поэтому: (1) csproj-таргет `CopyKernelTraceControlToPublish`
  копирует DLL из пакета TraceEvent в `$(PublishDir)amd64\`; (2) `Program.Main` выставляет
  `Environment.CurrentDirectory = AppContext.BaseDirectory`. Без этого ETW падает с
  `Win32Exception (126): The specified module could not be found` и приложение уходит в polling.
- **Trimming с WinForms запрещён SDK** (NETSDK1175). NativeAOT не используется (нужен MSVC).
- В ограниченной песочнице дочерние процессы могут не иметь записи в `%LOCALAPPDATA%`/`%TEMP%`,
  поэтому для тестов задавайте `TORRENTWATCH_DATA_DIR` внутри рабочей папки, а для single-file —
  `DOTNET_BUNDLE_EXTRACT_BASE_DIR`. Для `makensis` при ошибке `mmap` задайте `TEMP`/`TMP` внутри
  workspace. Не запускайте GUI-приложение из shell без перенаправления stdout/stderr в файлы
  (дочерний процесс держит pipe, команда «зависает»); используйте
  `Start-Process -RedirectStandardOutput ... -RedirectStandardError ...`.
- Пока работает установленная копия, она держит mutex `Local\TorrentWatch.SingleInstance.*` —
  задавайте `TORRENTWATCH_INSTANCE=.test` для тестового экземпляра.
- Версия должна совпадать: `src/TorrentWatch.csproj` (`<Version>`), `installer/TorrentWatch.nsi`
  (`!define VERSION`, `VIProductVersion`), `installer/build-installer.ps1` (`-Version`).

## Тесты

- `--selftest` — 12 проверок детектора на синтетике (включая повтор уведомлений по
  `RepeatNotifySeconds` и прекращение после остановки трафика).
- `--poll-probe 5` — что видит резервный режим (работает без админа).
- `--etw-probe 3` — проверка ETW (нужен админ; без админа ожидаемо `Access Denied`,
  но не `module could not be found`).
- `--test-toast` — тост; при запрете записи в HKCU Toolkit падает, TrayApp показывает balloon.
- `--telegram-check` / `--test-telegram` — проверка/отправка в Telegram реальными кредами из
  `config.json`/`secretsFile`. `--test-telegram` шлёт реальное сообщение пользователю!
- `--install-autostart` / `--remove-autostart` / `--autostart-xml` — задача планировщика
  `TorrentWatch` (XML для `schtasks /Create /XML`, UTF-16 BOM, `ExecutionTimeLimit PT0S`,
  `RunLevel HighestAvailable`, `UserId` = текущий пользователь elevated-процесса).
  **`--remove-autostart` убивает запущенные экземпляры TorrentWatch — не запускать в тестах без нужды!**
  `--install-autostart` без админа безопасно завершается с кодом 1.

## Секреты (важно для публичного репозитория)

- В исходниках, README и AGENTS не должно быть токенов Telegram, chatId, личных путей и имён
  чужих секретных файлов. Токен и chatId задаёт пользователь: через окно «Настройки Telegram…»
  (трей) → `config.json` в `%LOCALAPPDATA%\TorrentWatch`, либо через необязательный
  `telegram.secretsFile` (плоский YAML, ключи `botTokenKey`/`chatIdKey`, по умолчанию
  `telegram_bot_token`/`telegram_chat_id`).
- `dist/`, `_tools/`, `src/bin/`, `src/obj/`, `config.json`, `*.log` — в `.gitignore`.
  Релизные бинарники — через Releases, не в git (exe >100 МБ).
- `TelegramService` никогда не логирует токен; в `Describe()`/логах только chatId и статус.
- Перед публикацией: `rg -n -i "api\.telegram|botToken|[0-9]{8,}:[A-Za-z0-9_-]{30,}"` и проверка,
  что в diff нет `config.json`.

## Что важно не сломать

- ETW `Microsoft-Windows-Kernel-Network` — единственный источник, видящий реальные адреса пиров
  до туннеля прокси/VPN. Это ядро детектора.
- `AlertForm`/`TelegramSettingsForm` вызываются только из UI-потока; мутации конфига (`ApplyMute`,
  `ApplyTelegramSettings`) маршалятся в UI-поток через `_invoker` (скрытая форма), `Evaluate` тоже
  идёт в UI-потоке таймера — блокировок конфига нет. При смене настроек Telegram старый сервис
  `Dispose()`-ится и создаётся новый (long polling перезапускается).
- `Shutdown()` должен остановить таймер, Telegram, ETW/poller, трей; освободить мьютекс.
- Уведомления повторяются каждые `Detection.RepeatNotifySeconds` (60 с), пока трафик выше порога:
  в `Detector.Evaluate()` `LastNotifyMs` обновляется на каждом алерте. Поле `cooldownMinutes`
  удалено; `ConfigStore.CurrentVersion = 3`, миграция старых конфигов сохраняет заданные
  пользователем поля Telegram.
- `ConfigStore.ConfigDir` / `Log.LogDir` учитывают `TORRENTWATCH_DATA_DIR`.
- Иконка: `installer/make-icon.ps1` (запускать в pwsh 7) генерирует `src/app.ico`; она вшита в
  exe (`<ApplicationIcon>`) и установщик (`MUI_ICON`).

## Установщик (NSIS)

- `installer/TorrentWatch.nsi`: секции `SecMain` (индекс 0, обязательная) и `SecAutostart`
  (индекс 1, по умолчанию включена). Проверка выбора автозапуска в `SecMain` — через
  `SectionGetFlags 1` + `SF_SELECTED` (макрос `${SectionIsSelected}` с именем секции не работает).
- Установщик вызывает `TorrentWatch.exe --install-autostart`, в конце — `schtasks /Run /TN TorrentWatch`;
  деинсталлятор — `--remove-autostart`, удаляет файлы/ключи и спрашивает про `%LOCALAPPDATA%\TorrentWatch`.
- Сгенерированный `.nsi` пишется с UTF-8 BOM и компилируется с `/INPUTCHARSET UTF8`.
- NSIS 3.11 (zip): `https://downloads.sourceforge.net/project/nsis/NSIS%203/3.11/nsis-3.11.zip`
  (SourceForge `/download` может отдавать 403; зеркало `downloads.sourceforge.net` работает).
