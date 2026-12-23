<div align="center">
<img src="gui-src/ZapretControl.App/Assets/app-256.png" width="112" alt="Zapret Control" />

# Zapret Control

**Красивый русскоязычный GUI для zapret-discord-youtube: подключение в один клик, проверка способов, пинги, обновления и все возможности service.bat без консоли.**

[![Release](https://img.shields.io/github/v/release/haurtst/Zapret-Control?style=flat-square&label=release&color=2bbc8a)](https://github.com/haurtst/Zapret-Control/releases/latest)
![Windows x64](https://img.shields.io/badge/Windows-10%20%7C%2011%20x64-0078D4?style=flat-square&logo=windows&logoColor=white)
![.NET 8](https://img.shields.io/badge/.NET-8-512BD4?style=flat-square&logo=dotnet&logoColor=white)
![Русский интерфейс](https://img.shields.io/badge/интерфейс-русский-2f81f7?style=flat-square)

<br/>

<a href="https://github.com/haurtst/Zapret-Control/releases/download/v1.5/Zapret-Control-1.5-windows-x64.exe">
<img src="https://img.shields.io/badge/⬇%20Скачать-Windows%20x64%20v1.5-2bbc8a?style=for-the-badge&logo=windows&logoColor=white" alt="Скачать Zapret Control 1.5 для Windows x64" />
</a>

<sub>Версия <b>1.5</b> · Windows 10/11 x64 · один самодостаточный EXE · 63,6 МБ · <a href="https://github.com/haurtst/Zapret-Control/blob/main/gui-src/ZapretControl.App">открытый исходный код</a></sub>

</div>

> [!IMPORTANT]
> **Zapret Control — это графическая оболочка, а не самостоятельный обход.** Ему нужна установленная сборка [zapret-discord-youtube от Flowseal](https://github.com/Flowseal/zapret-discord-youtube/releases/latest). Скачайте её, распакуйте и положите `Zapret Control.exe` в корень — рядом с `bin`, `lists` и `service.bat`.

## 📥 Скачать и установить

1. **Скачайте [Zapret-Control-1.5-windows-x64.exe](https://github.com/haurtst/Zapret-Control/releases/download/v1.5/Zapret-Control-1.5-windows-x64.exe)** — 66 705 634 байта.
2. **Скачайте и распакуйте [zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube/releases/latest)**. Для лучшей совместимости используйте актуальную версию 2.0.0; поддерживается и 1.10.2.
3. Положите скачанный EXE в папку zapret и запустите его. Подтвердите UAC, выберите способ на вкладке **«Подключение»** и нажмите **«Подключить»**.

**Уже пользуетесь Zapret Control?** Просто замените старый EXE новым. Списки, профили, отчёты и настройки сохраняются. Обновлять zapret можно прямо из программы: **«Обновления» → «Скачать и установить»**.

> [!TIP]
> Нужен только один файл — .NET Runtime и WPF уже внутри. Права администратора обязательны для подключения, проверки способов и управления службами. Если отменить UAC, приложение откроется в ограниченном режиме.

## ✨ Почему Zapret Control удобнее

| | Обычный `service.bat` | Zapret Control |
| --- | --- | --- |
| Выбор обхода | Ввод номера в консоли | Карточки способов с поиском, тегами и рейтингом |
| Проверка | Запуск отдельного скрипта | Встроенные HTTP/TLS-проверки, Ping, отчёты и рекомендация |
| Обновление zapret | Скачать архив и заменить файлы вручную | Кнопка «Скачать и установить»: официальный ZIP, проверка SHA-256, резервная копия |
| Настройки | Цифры и текстовые меню | Game Filter, YouTube WS, IPSet, службы и автопроверка в одном центре |
| Диагностика | Читать вывод PowerShell в консоли | Понятные карточки OK / предупреждение / ошибка |
| Точка входа | Консоль и BAT-команды | Современное окно с тёмной темой, треем и уведомлениями |

## 🖼️ Как выглядит

| Подключение | Сервис и настройки |
| --- | --- |
| ![Главное окно](gui-src/docs/screenshots/home.png) | ![Сервис и настройки](gui-src/docs/screenshots/service.png) |

| Обновления zapret | Проверка способов |
| --- | --- |
| ![Обновления](gui-src/docs/screenshots/updates.png) | ![Проверка способов](gui-src/docs/screenshots/test.png) |

Скриншоты сделаны из сборки 1.5 на реальной рабочей папке zapret 2.0.0: 24 способа, установленный драйвер, актуальный отчёт. В таблице «Пинги» ниже используются демонстрационные значения задержек.

| Пинги ресурсов | О программе |
| --- | --- |
| ![Пинги](gui-src/docs/screenshots/pings.png) | ![О программе](gui-src/docs/screenshots/about.png) |

## 🆕 Что нового в 1.5

**Исправлена установка службы Windows из вкладки «Сервис и настройки».** Приложение теперь запрашивает у менеджера служб право `SC_MANAGER_CREATE_SERVICE`, необходимое для `CreateService`; раньше открывался handle только с `CONNECT`, из-за чего даже под администратором возникала ошибка «Отказано в доступе». Права проверяются **до остановки текущего подключения**: если их действительно не хватает, обход продолжает работать, а в журнал пишется понятная причина с кодом ошибки.

## Возможности версии 1.4

**Всё меню `service.bat` переехало в GUI.** Откройте вкладку **«Сервис и настройки»**:

- **Служба Windows:** установить для выбранного способа, переустановить, проверить статус, удалить `zapret`/`WinDivert`/`WinDivert14`.
- **Game Filter:** режимы TCP/UDP и собственные диапазоны портов; значения реально подставляются в аргументы способов.
- **IPSet Filter:** режимы `loaded`, `none`, `any`, резервная копия и обновление официального ipset из GitHub.
- **YouTube WS:** `disabled`, `ws-disorder`, `ws-disorder2`, `ws-fake`.
- **Auto-Update Check:** включение и выключение автопроверки обновлений zapret.
- **Replace Active Fakes:** замена `ACTIVE_DISCORD_UDP.bin` и `ACTIVE_GAME_UDP.bin` с определением текущего файла по SHA-256.
- **Hosts, диагностика окружения, тесты и очистка кэша Discord** — без ввода команд в консоль.

## 🛠️ Возможности

### Подключение и способы
- Читает `general*.bat` напрямую и поддерживает оба поколения: **`winws.exe`** из 1.10.2 и **`winws2.exe` + Lua** из 2.0.0.
- Показывает статусы по свежим отчётам: «Работает», «Почти работает», «С перебоями», «Не работает», «Ошибка запуска». В 2.0.0 определяется **24 способа**.
- Поиск по названию, файлу, методу и тегу; фильтры «Все», «Рабочие», «Проблемные», «Без проверки».
- Активное подключение можно переключать без ручного запуска BAT-файлов.

### Проверка и аналитика
- Встроенные проверки **HTTP/1.1, TLS 1.2, TLS 1.3** и Ping по целям из `utils\targets.txt`; для стандартного набора — 36 HTTP/TLS-проверок и 16 Ping-целей на способ.
- Рекомендуемый способ отмечается звездой, результаты сохраняются в совместимые отчёты и историю.
- Отдельная вкладка **«Пинги»**: Discord, YouTube, Google, Cloudflare; средний и минимальный отклик, цветовые пороги и автообновление каждые 30 секунд, пока вкладка открыта.
- Журнал событий и вывода `winws`, копирование журнала и быстрый переход к файлам.

> [!NOTE]
> **35/36 в списке способов и 15/16 на вкладке «Пинги» — разные метрики.** Первое — HTTP/TLS-проверки из свежего отчёта, второе — живые ICMP-ответы ресурсов. Они не обязаны совпадать; ICMP может быть заблокирован провайдером, даже если сайт открывается.

### Обновления без браузера
- Автопроверка zapret раз в 6 часов (можно выключить), ручная проверка и просмотр релизных заметок.
- **«Скачать и установить»** загружает только официальный ZIP Flowseal, сверяет размер и SHA-256 из GitHub API, распаковывает и устанавливает поверх сборки.
- Перед обновлением останавливает подключение, выгружает службы и драйвер WinDivert, сохраняет `lists\*-user.txt`, рабочий `ipset-all.txt`, `utils\*.enabled` и настройки. При ошибке — откат из резервной копии.

### Комфорт
- Тёмная современная тема, аккуратные карточки и понятные пустые состояния.
- Сворачивание в системный трей: подключение продолжает работать. Полный выход — через меню значка или вкладку «Сервис и настройки».
- Состояние (выбранный способ, размер окна, последнее уведомление) сохраняется между запусками.

## 🛡️ Безопасность и честные ограничения

- **Только официальный источник обновлений.** ZIP принимается только с `github.com/Flowseal/zapret-discord-youtube/releases/download/...`; редиректы допустимы только на GitHub. Подменённая контрольная сумма или Zip Slip-путь отклоняются.
- **Исходный код открыт.** Его можно прочитать и собрать самостоятельно: [gui-src/ZapretControl.App](gui-src/ZapretControl.App), [gui-src/ZapretControl.Core](gui-src/ZapretControl.Core), [gui-src/ZapretControl.Tests](gui-src/ZapretControl.Tests).
- **Нет телеметрии и отправки ваших данных.** Сетевые запросы идут только по HTTPS к GitHub и официальным адресам Flowseal; IP, списки и отчёты никуда не передаются.
- **Целостность файла.** SHA-256 версии 1.5: `93d6c1ade6cd5217854faaae4d39975e2a21e2bf94593cd5b45d6d70b5323b7c`. Он совпадает с digest ассета в GitHub Releases. Размер: 66 705 634 байта.
- **Неподписанный EXE.** У открытого проекта нет сертификата Code Signing, поэтому Windows SmartScreen может показать предупреждение. Сравните SHA-256; не отключайте защиту Windows и антивирус ради запуска непроверенного файла.
- **Антивирусы и античиты.** GUI не читает и не изменяет память игр, не внедряет DLL и не эмулирует ввод. Но сам zapret запускает `winws2.exe` с драйвером ядра **WinDivert**, поэтому возможны ложные срабатывания антивирусов, а игры с kernel-античитами могут блокировать такой обход или считать его нарушением правил. Перед игрой с античитом полностью закройте GUI через трей → «Выход» и нажмите «Удалить службы», чтобы выгрузить WinDivert.
- **Неофициальный проект.** Zapret Control не связан с Flowseal или авторами zapret-discord-youtube. Оригинальный проект и его лицензия: [Flowseal/zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube).

## ❓ Частые вопросы

<details>
<summary><b>Почему я скачал EXE, а это не самостоятельный обход?</b></summary>

Zapret Control — интерфейс к zapret-discord-youtube, а не замена его ядру и спискам. Сначала установите сборку Flowseal и положите EXE в её корень. Обновления самой сборки GUI затем сможет скачивать сам.
</details>

<details>
<summary><b>Это безопасно? Почему антивирус ругается?</b></summary>

Исходники и контрольная сумма опубликованы в этом репозитории. Предупреждение SmartScreen типично для новых неподписанных EXE. У самого zapret есть драйвер WinDivert и сетевые списки, которые защитные эвристики иногда считают подозрительными. Не отключайте антивирус: проверьте SHA-256 и загружайте файл только из официального релиза.
</details>

<details>
<summary><b>Можно ли играть в игры с античитом?</b></summary>

Считайте инструмент несовместимым с играми, где правила запрещают сторонние сетевые драйверы/обходы. Даже если античит технически не ругается, санкции возможны по правилам игры. Перед запуском игры выйдите из GUI через трей и выгрузите службы.
</details>

<details>
<summary><b>Приложение пишет, что файл WinDivert64.sys занят. Что делать?</b></summary>

В v1.4 нажмите **«Сервис и настройки» → «Удалить службы»** и повторите установку. Установщик сам выгружает `zapret`, `WinDivert` и `WinDivert14`; проверка занятых файлов выполняется до изменения сборки.
</details>

<details>
<summary><b>Где журналы и резервные копии?</b></summary>

Журналы: `%LOCALAPPDATA%\ZapretControl\logs`. Скачанные обновления и резервные копии: `%LOCALAPPDATA%\ZapretControl\updates`. Настройки интерфейса: `%LOCALAPPDATA%\ZapretControl\state.json`. Они не попадают в папку zapret и не затрагивают ваши списки.
</details>

<details>
<summary><b>Требования</b></summary>

Windows 10 или 11 x64. Для базовых функций — права администратора. Для «Тестов конфигурации zapret» нужен PowerShell, для сборки из исходников — .NET 8 SDK. Приложению нужна установленная zapret-discord-youtube 1.10.2 или 2.0.0.
</details>

## 🧑‍💻 Для разработчиков

Проект состоит из трёх частей:

| Каталог | Назначение |
| --- | --- |
| [gui-src/ZapretControl.App](gui-src/ZapretControl.App) | WPF-интерфейс, ViewModels, службы, трей |
| [gui-src/ZapretControl.Core](gui-src/ZapretControl.Core) | Парсер BAT, проверки, отчёты, установщик обновлений, настройки |
| [gui-src/ZapretControl.Tests](gui-src/ZapretControl.Tests) | Модульные и интеграционные проверки |

Сборка из корня папки zapret:

```powershell
dotnet run --project gui-src\ZapretControl.Tests\ZapretControl.Tests.csproj -c Release -- (Get-Location).Path --self-test-settings
dotnet publish gui-src\ZapretControl.App\ZapretControl.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o gui-src\publish
```

Полезные ключи предпросмотра: `--no-elevate`, `--preview-admin`, `--preview-disconnected`, `--preview-pings`, `--preview-update live`, `--screenshot <путь.png> --page home|test|pings|updates|service|log|about`.

**История версий и загрузки:** [GitHub Releases](https://github.com/haurtst/Zapret-Control/releases). **Исходники:** [main/gui-src](https://github.com/haurtst/Zapret-Control/tree/main/gui-src).

---

<sub>Благодарности: [Flowseal/zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube) (MIT) — оригинальный проект; [WinDivert](https://github.com/basil00/WinDivert) — драйвер перехвата пакетов; Material Design Icons (Apache 2.0) — основа иконок интерфейса.</sub>
