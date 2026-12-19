# Русификатор модов KSP

Неофициальный русский перевод модов Kerbal Space Program 1.12: названия и описания деталей, строки локализации, у которых не было русского, и надписи, зашитые прямо в код модов. Файлы самих модов не меняются. Перевод машинный, с вычиткой. Сделан под сборку RSS / RO / RP-1, но работает с любым набором модов: непереведённое просто остаётся на английском.

*Unofficial Russian translation for KSP 1.12 mods: part names and descriptions, missing `ru` localization tags, and strings hard-coded in mod DLLs (translated at render time by a small Harmony plugin).*

## Состав

| Файл | Что это |
|---|---|
| `GameData/WLAXID_RuLocalization/ru-tags.cfg` | строки локализации модов без русского перевода |
| `ru-parts.cfg`, `ru-parts2.cfg` | названия, описания и производители деталей (патчи ModuleManager, проход `:FINAL`) |
| `ru-xhints.cfg` | строка «Для чего: …» в начале описания детали и русские слова для поиска в ангаре |
| `ru-stockfix.cfg` | исправление ошибки родного перевода игры в карточке детали |
| `Plugins/RuLocRuntime.dll`, `PluginData/ru-runtime.txt` | перевод надписей «на лету» по словарю `английский<TAB>русский` |
| `src/` | исходник плагина и скрипт сборки |

Плагин подменяет английские надписи при отрисовке (IMGUI, UI.Text, TextMeshPro), понимает шаблоны с `{0}` и `{*}`, переводит многострочные надписи по строкам и перечитывает словарь без перезапуска игры, если файл изменился. Надписи, которых нет в словаре, он записывает в `PluginData/untranslated.txt`.

## Установка

Нужны [ModuleManager](https://github.com/sarbian/ModuleManager) и [Harmony](https://github.com/KSPModdingLibs/HarmonyKSP).

1. Соберите плагин (нужен только Windows, компилятор берётся из .NET Framework 4):
   ```powershell
   powershell -ExecutionPolicy Bypass -File src\build.ps1 -KspDir "D:\Games\Kerbal Space Program" -Install
   ```
   Без `-Install` DLL просто соберётся в `GameData\WLAXID_RuLocalization\Plugins`.
2. Или скопируйте папку `GameData/WLAXID_RuLocalization` в `GameData` игры вручную (DLL при этом надо собрать или взять из релиза).
3. В игре выберите русский язык.

Чтобы вернуть английский, удалите папку `WLAXID_RuLocalization`. Если стояла старая версия в папке `zzz_RuLocalization`, удалите её.

## Исправления

Опечатки и неудачные переводы — в ишью или пулреквестом в `PluginData/ru-runtime.txt` (одна строка — одна надпись, табуляция между оригиналом и переводом; `\n` — перевод строки).

## Лицензия

Код плагина (`src/`) — MIT, см. [LICENSE](LICENSE). Переводы (файлы в `GameData/`) — [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/): это производные от текстов модов, права на оригинальные тексты принадлежат их авторам.
