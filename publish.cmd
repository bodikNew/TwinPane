@echo off
chcp 65001 >nul
rem ============================================================================
rem  TwinPane: збірка релізу.
rem
rem  Використання:
rem     publish.cmd [portable ^| full] [win-x64 ^| win-arm64]
rem
rem     portable  (типово) - невеликий exe, потрібен .NET 8 Desktop Runtime
rem     full               - самодостатній exe, .NET вбудовано (великий)
rem
rem  Перед збіркою запускаються тести; щоб їх пропустити: set SKIP_TESTS=1
rem  Результат: publish\TwinPane-^<версія^>-^<режим^>-^<архітектура^>.zip
rem  Версія береться з ^<Version^> у TwinPane.csproj.
rem
rem  Усі параметри публікації передаються прямо в dotnet publish: так вони точно
rem  застосовуються (властивості з .pubxml підхоплюються надто пізно, і
rem  SelfContained у них ігнорується).
rem ============================================================================
setlocal
cd /d "%~dp0"

set "MODE=%~1"
if "%MODE%"=="" set "MODE=portable"
set "ARCH=%~2"
if "%ARCH%"=="" set "ARCH=win-x64"

set "SC="
if /i "%MODE%"=="portable" set "SC=false"
if /i "%MODE%"=="full" set "SC=true"
if "%SC%"=="" (
    echo Невідомий режим "%MODE%". Дозволено: portable, full.
    exit /b 2
)
if /i not "%ARCH%"=="win-x64" if /i not "%ARCH%"=="win-arm64" (
    echo Невідома архітектура "%ARCH%". Дозволено: win-x64, win-arm64.
    exit /b 2
)

where dotnet >nul 2>&1
if errorlevel 1 (
    echo Не знайдено dotnet. Встановіть .NET 8 SDK: https://dotnet.microsoft.com/download
    exit /b 1
)

rem --- версія з csproj ---
set "VERSION="
for /f "usebackq delims=" %%v in (`powershell -NoProfile -Command "(Select-Xml -Path 'TwinPane.csproj' -XPath '//Version').Node.InnerText"`) do set "VERSION=%%v"
if "%VERSION%"=="" set "VERSION=0.0.0"

set "OUT=%~dp0publish\%MODE%-%ARCH%"
set "ZIP=%~dp0publish\TwinPane-%VERSION%-%MODE%-%ARCH%.zip"

rem --- параметри публікації ---
set "PUBLISH_ARGS=-c Release -r %ARCH% --self-contained %SC% -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishReadyToRun=false -p:DebugType=none -p:DebugSymbols=false"
if /i "%MODE%"=="full" set "PUBLISH_ARGS=%PUBLISH_ARGS% -p:EnableCompressionInSingleFile=true"

echo.
echo === TwinPane %VERSION%  [%MODE%, %ARCH%] ===

rem --- тести ---
if "%SKIP_TESTS%"=="1" (
    echo [1/3] Тести пропущено ^(SKIP_TESTS=1^)
) else (
    echo [1/3] Тести...
    dotnet test TwinPane.Tests -c Release --nologo -v q
    if errorlevel 1 (
        echo.
        echo Тести не пройшли: збірку скасовано.
        exit /b 1
    )
)

rem --- публікація ---
echo [2/3] Публікація... ^(для full при першому запуску завантажуються пакети середовища, потрібен інтернет^)
if exist "%OUT%" rmdir /s /q "%OUT%"
dotnet publish TwinPane.csproj %PUBLISH_ARGS% -o "%OUT%" --nologo -v q
if errorlevel 1 (
    echo.
    echo Публікація завершилась помилкою.
    exit /b 1
)

rem --- перевірка результату ---
set "EXE=%OUT%\TwinPane.exe"
if not exist "%EXE%" (
    echo Не знайдено %EXE%
    exit /b 1
)
for %%f in ("%EXE%") do set "SIZE=%%~zf"
set /a SIZE_MB=%SIZE% / 1048576
echo    TwinPane.exe: %SIZE_MB% МБ
if /i "%MODE%"=="full" if %SIZE% LSS 30000000 (
    echo Помилка: очікувався самодостатній exe ^(понад 30 МБ^), а вийшов малий. .NET не вбудовано.
    exit /b 1
)
if /i "%MODE%"=="portable" if %SIZE% GTR 30000000 (
    echo Помилка: portable-збірка завелика ^(понад 30 МБ^). Схоже, .NET вбудовано.
    exit /b 1
)

rem --- архів ---
echo [3/3] Архів...
if exist "%ZIP%" del /q "%ZIP%"
powershell -NoProfile -Command "Compress-Archive -Path '%OUT%\*' -DestinationPath '%ZIP%' -CompressionLevel Optimal"
if errorlevel 1 (
    echo Не вдалося створити архів.
    exit /b 1
)

echo.
echo Готово:
echo    папка: %OUT%
echo    архів: %ZIP%
dir /b "%OUT%"
exit /b 0
