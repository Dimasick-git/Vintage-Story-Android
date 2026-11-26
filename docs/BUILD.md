# Сборка Vintage Story Android

[Назад к проекту](../README.md)

Для сборки нужны установленная Vintage Story 1.22.7, Mono.Cecil, JDK 21, Android SDK 36, NDK 29.0.14206865 и CMake 3.22.1. Патчеры собираются под .NET 9. Хост и профиль, которые ссылаются на игровые сборки 1.22.7, собираются SDK .NET 10 с целевым фреймворком `net10.0`.

В клоне этого репозитория исходники GLFW находятся прямо в `glfw/`. Откройте PowerShell в корне клона.

## Подготовка игровых файлов

Укажите путь к своей установке и Mono.Cecil. Используйте пустой рабочий каталог за пределами репозитория.

```powershell
$game = 'C:\Games\Vintage Story'
$cecil = 'C:\Tools\Mono.Cecil.dll'
$work = 'C:\Build\Vintage-Story-Android'
$stage = Join-Path $work 'vintagestory'
New-Item -ItemType Directory -Path $stage

foreach ($name in @('assets', 'Lib', 'Mods', 'Eto.dll', 'Vintagestory.dll',
    'VintagestoryAPI.dll', 'VintagestoryLib.dll', 'Vintagestory.runtimeconfig.json')) {
    Copy-Item -LiteralPath (Join-Path $game $name) -Destination $stage -Recurse
}

dotnet build tools/PatchAndroid "-p:CecilPath=$cecil" -o "$work/patch-android"
dotnet "$work/patch-android/PatchAndroid.dll" $game $stage
```

Патчер пишет результат в рабочую копию. Соберите профиль, примените его к уже пропатченной игровой DLL и соберите хост.

```powershell
dotnet build managed/HorizonProfiles -p:TargetFramework=net10.0 `
    -p:VintageAndroid=true "-p:GameRoot=$stage" -o "$work/profiles"
Copy-Item -LiteralPath "$work/profiles/VintageHorizonProfiles.dll" -Destination "$stage/Lib/"

dotnet build tools/PatchLocalModes "-p:CecilReferencePath=$cecil" -o "$work/patch-profiles"
$lib = "$stage/VintagestoryLib.dll"
$sha = (Get-FileHash -LiteralPath $lib -Algorithm SHA256).Hash.ToLowerInvariant()
dotnet "$work/patch-profiles/PatchLocalModes.dll" $lib "$work/VintagestoryLib.profile.dll" `
    $sha $stage "$stage/Lib/VintageHorizonProfiles.dll" "$work/profile-patch.json" --android
Copy-Item -LiteralPath "$work/VintagestoryLib.profile.dll" -Destination $lib -Force

dotnet build managed/AndroidHost -p:TargetFramework=net10.0 `
    -p:UseAppHost=false "-p:NxGameDir=$stage" -o "$work/host"
foreach ($name in @('VintageAndroidHost.dll', 'VintageAndroidHost.deps.json',
    'VintageAndroidHost.runtimeconfig.json')) {
    Copy-Item -LiteralPath "$work/host/$name" -Destination $stage
}
```

Версия `Microsoft.NETCore.App` в `VintageAndroidHost.runtimeconfig.json` должна соответствовать Android-рантайму в `app/src/main/assets/dotnet-runtime.tgz`. В тестовой сборке использовался `10.0.7-dev`.

## Нативные библиотеки и APK

Для конфигурации 0.8.3 применяется [патч LTW](../tools/PatchAndroid/ltw-abd4672c6a-world.patch) к ревизии `abd4672c6a`. В каталоге исходников LTW примените патч через `git apply` и соберите `libltw.so` для `arm64-v8a`.

Команда `./gradlew :app:mergeDebugNativeLibs` без `vsAndroidNativeLibs` собирает библиотеки Android-загрузчика и GLFW. Для итогового APK подготовьте `native-libs/arm64-v8a/` со следующими файлами:

- собранные `libdnbootstrap.so`, `libpojavexec.so` и `libglfw.so`
- `libnethost.so` из `app/src/main/cpp/nethost/` и библиотеки из `app/src/main/jniLibs/arm64-v8a/`
- пропатченная `libltw.so`

OpenAL и ANGLE добавляются через зависимости Gradle.

Создайте каталог ресурсов для Gradle. Полный APK использует архив `game-payload.tgz` с папкой `vintagestory/` внутри.

```powershell
$assets = Join-Path $work 'apk-assets'
New-Item -ItemType Directory -Path $assets
tar -czf "$assets/game-payload.tgz" -C $work vintagestory

$native = Join-Path $work 'native-libs'
.\gradlew.bat "-PvsAndroidNativeLibs=$native" "-PvsAndroidGameAssets=$assets" :app:assembleDebug
```

APK появится в `app/build/outputs/apk/debug/`. Для варианта обновления подготовьте в каталоге ресурсов папку `game-update/`, сохранив пути из [BundledGameUpdate.java](../app/src/main/java/git/artdeell/dnbootstrap/assets/BundledGameUpdate.java), и запишите номер ревизии в `game-update/revision.txt`. Установленные версии обновляются при совпадении идентификатора приложения и подписи.
