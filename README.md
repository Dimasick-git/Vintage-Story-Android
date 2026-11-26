# Vintage Story Android

Порт Vintage Story для Android ARM64 на основе VSMobile и MojoLauncher GLFW. Для сборки с игрой нужна собственная копия Vintage Story.

## Управление

- Джойстик отвечает за ходьбу. Сильный наклон вперёд включает бег, движение дальше фиксирует автобег.
- Кнопка приседа рядом с джойстиком работает как переключатель. Повторное нажатие возвращает обычную стойку.
- Потяни правую часть экрана для поворота камеры. Короткое касание ставит выбранный блок на грань под прицелом. Удержание копает или использует предмет.
- В меню и инвентаре движение двух пальцев вверх или вниз прокручивает наведённый список. Одним пальцем можно нажимать и перетаскивать.
- Язык игры выбирается в настройках интерфейса. Стандартные сенсорные кнопки используют русские и английские подписи.

## Структура проекта

| Путь | Содержимое |
| --- | --- |
| `app/` | Android-приложение, установка компонентов, тач и загрузка .NET |
| `glfw/` | Исходники GLFW для Android с изменениями порта |
| `managed/` | Хост игры и локальные профили |
| `tools/` | Патчеры совместимости и патч LTW |

## Сборка

Проект рассчитан на Android SDK 36, CMake 3.22.1 и ARM64. Для Gradle используется JDK 21. Патчер принимает исходную установку Vintage Story 1.22.7 и отдельную копию для Android. Параметр `CecilPath` указывает на Mono.Cecil.dll.

```powershell
dotnet build tools/PatchAndroid "-p:CecilPath=<path-to-Mono.Cecil.dll>" -o <patcher-output>
dotnet <patcher-output>/PatchAndroid.dll <original-game> <android-stage>
```

Для сборки локального профиля используются `managed/HorizonProfiles` с параметрами `VintageAndroid=true` и `GameRoot`, а также `tools/PatchLocalModes` с параметром `CecilReferencePath`. Патчер профиля принимает исходную и выходную DLL, SHA-256 исходной DLL, корень игры, DLL профилей, путь к отчёту и флаг `--android`. Хост `managed/AndroidHost` собирается с параметром `NxGameDir`, указывающим на папку с игровыми ссылочными сборками. Для API игры 1.22.7 нужна среда сборки .NET 10.

Полная APK-сборка принимает каталог нативных библиотек с подкаталогом `arm64-v8a`, а также каталог ресурсов сборки. В последнем лежат `game-payload.tgz` с каталогом `vintagestory/` и `game-update/` с обновляемыми файлами из списка в `BundledGameUpdate.java`. Версию обновления задаёт `game-update/revision.txt`. Для LTW из ревизии `abd4672c6a` применяется `tools/PatchAndroid/ltw-abd4672c6a-world.patch`.

```powershell
.\gradlew.bat "-PvsAndroidNativeLibs=<native-libs>" "-PvsAndroidGameAssets=<game-assets>" :app:assembleDebug
```

[Оригинальный Android-загрузчик VSMobile](https://github.com/VSMobile/dnbootstrap) · [MojoLauncher GLFW](https://github.com/MojoLauncher/glfw) · [Vintage Story](https://www.vintagestory.at/)
