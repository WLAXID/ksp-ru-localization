# Русификатор модов KSP

Неофициальный русский перевод модов Kerbal Space Program 1.12: названия и описания деталей, строки локализации, у которых не было русского, и надписи, зашитые прямо в код модов. Файлы самих модов не меняются. Перевод машинный, с вычиткой. Сделан под сборку RSS / RO / RP-1, но работает с любым набором модов: непереведённое просто остаётся на английском.

*Unofficial Russian translation for KSP 1.12 mods: part names and descriptions, missing `ru` localization tags, and strings hard-coded in mod DLLs (translated at render time by a small Harmony plugin).*

## Состав

| Файл | Что это |
|---|---|
| `GameData/WLAXID_RuLocalization/ru-tags.cfg` | строки локализации модов без русского перевода |
| `ru-parts.cfg`, `ru-parts2.cfg` | названия, описания и производители деталей (патчи ModuleManager, проход `:FINAL`) |
| `ru-rp1.cfg`, `ru-milestones.cfg` | интерфейс RP-1 и тексты газетных заметок о достижениях |
| `ru-mods-ui.cfg`, `ru-mods-parts.cfg` | интерфейс и детали модов, у которых нет русского |
| `ru-xhints.cfg` | строка «Для чего: …» в начале описания детали и русские слова для поиска в ангаре |
| `ru-stockfix.cfg` | исправление ошибки родного перевода игры в карточке детали |
| `Plugins/RuLocRuntime.dll`, `PluginData/ru-runtime.txt` | перевод надписей «на лету» по словарю `английский<TAB>русский` |
| `src/` | исходник плагина и скрипт сборки |

Плагин подменяет английские надписи при отрисовке (IMGUI, UI.Text, TextMeshPro), понимает шаблоны с `{0}` и `{*}`, переводит многострочные надписи по строкам и перечитывает словарь без перезапуска игры, если файл изменился. Надписи, которых нет в словаре, он записывает в `PluginData/untranslated.txt`.

## Какие моды переведены

Версия 1.8: около 23,4 тыс. записей словаря, 3480 строк локализации, 1105 деталей. Объём разный: у одних модов переведено всё, что видно в игре, у других только то, что встретилось при игре на сборке RSS / RO / RP-1.

**Карьера и реализм:** RP-1 (окна, контракты, программы, руководители, наука, журнал изменений), Realism Overhaul, Real Solar System, RSS DateTime, ROEngines, ROCapsules, ROTanks, ROHeatshields, ROLib, ROUtils, RO Loading Images, Real Fuels, Real Antennas, RealChute, TestFlight, Kerbalism (и KerbalismConfig), Principia, Ferram Aerospace Research, Kopernicus, Contract Configurator, Custom Barn Kit, Custom Pre-Launch Checks, KSC Switcher, Kerbal Konstructs, Solver Engines, Advanced Jet Engine (AJE), Community Resource Pack.

**Детали:** стоковые детали (Squad) и ReStock / ReStock+, Procedural Parts, Procedural Fairings, B9 Procedural Wings, B9 Part Switch, Modular Launch Pads, Raidernick's Soyuz (RN_Soyuz), Firespitter, KSPWheel, Retractable Lifting Surface, Hull Camera VDS, CactEye, Tarsier Space Tech, ExoInstruments, RasterPropMonitor (JSI), FreeIva, Conformal Decals, SXT.

**Полёт и инструменты:** MechJeb 2, Kerbal Alarm Clock и Transfer Window Planner (TriggerTech), Trajectories, Lunar Transfer Planner, Atmosphere Autopilot, Skopos, RCS Build Aid, Engine Group Controller, Kerbal Joint Reinforcement, Kerbal Renamer.

**Графика и звук:** Scatterer, Environmental Visual Enhancements, TUFX, Deferred, Waterfall, SmokeScreen, Firefly, Volumetric Ground FX, Distant Object Enhancement, PlanetShine, KerbalFrost, KerbalFX, Cinematic Shaders, TexturesUnlimited, KSP Texture Loader, Texture Replacer.

**Интерфейс и служебное:** Editor Extensions Redux, Janitor's Closet, Hide Empty Filters, VAB Organizer, QuickMods, Toolbar Controller, Click Through Blocker, TweakScale, FShangarExtender, Community Category Kit, KSP Community Fixes, ModuleManager, Harmony, KSPBurst, SpaceTux Library, журналы изменений модов в окне Kerbal Changelog.

Плюс исправление ошибки в родном русском переводе игры (карточка детали: «Отклонение» → «Прочность»).

## Установка

Нужны [ModuleManager](https://github.com/sarbian/ModuleManager) и [Harmony](https://github.com/KSPModdingLibs/HarmonyKSP).

1. Скачайте архив из [последнего релиза](https://github.com/WLAXID/ksp-ru-localization/releases/latest) и распакуйте его в папку игры: папка `WLAXID_RuLocalization` должна оказаться в `GameData`.
2. В игре выберите русский язык.

Можно собрать плагин и самому (нужен только Windows, компилятор берётся из .NET Framework 4):
```powershell
powershell -ExecutionPolicy Bypass -File src\build.ps1 -KspDir "D:\Games\Kerbal Space Program" -Install
```
Без `-Install` DLL просто соберётся в `GameData\WLAXID_RuLocalization\Plugins`.

Чтобы вернуть английский, удалите папку `WLAXID_RuLocalization`. Если стояла старая версия в папке `zzz_RuLocalization`, удалите её.

## Исправления

Опечатки и неудачные переводы — в ишью или пулреквестом в `PluginData/ru-runtime.txt` (одна строка — одна надпись, табуляция между оригиналом и переводом; `\n` — перевод строки).

## Лицензия

Код плагина (`src/`) — MIT, см. [LICENSE](LICENSE). Переводы (файлы в `GameData/`) — [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/): это производные от текстов модов, права на оригинальные тексты принадлежат их авторам.
