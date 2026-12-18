# Budowa Kierownika ze źródeł

Potrzebujesz Windows x64, SDK .NET 10 i kompilatora Inno Setup 6 z polskim plikiem językowym.

Uruchom w katalogu repozytorium polecenie:

```powershell
.\installer\Build.ps1 -Compiler 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
```

Jeśli ISCC.exe jest w PATH, parametr `-Compiler` można pominąć. Ścieżkę do własnego SDK można wskazać przez `-DotNet`.

Skrypt kompiluje EXE win-x64 wymagający .NET Desktop Runtime 10 x64 i przygotowuje instalator z sumą SHA-256 w katalogu `Installfiles`. Opcja `-WorkDirectory` wskazuje katalog na pliki pośrednie. Przy pierwszej budowie skrypt pobiera oznaczony wersją pakiet Telegram Bot API dla Windows ze strony autora i sprawdza jego SHA-256. Pakiet można też przygotować wcześniej z lokalnego ZIP-a.

```powershell
.\installer\Prepare-BotApi.ps1 -Archive 'C:\Pobrane\telegram-bot-api-windows-x64-10.5.1.zip'
```

## Testy

Test uruchamia lokalną atrapę Bot API, używa fikcyjnych danych i zapisuje próbki we wskazanym katalogu. Zlecenia wyłączenia i restartu Windows oraz restartu NVDA są symulowane.

```powershell
.\installer\Prepare-BotApi.ps1
$sample = Join-Path (Get-Location) ('build\test-' + [Guid]::NewGuid().ToString('N'))
dotnet run --project .\tests\Kierownik.Verification.csproj -c Release -- $sample
```

Pakiet lokalnego Bot API jest również uruchamiany w osobnym teście z fikcyjnymi danymi. Test naprawy NVDA na własnym komputerze wymaga zalogowanej sesji oraz samodzielnie skonfigurowanego Telegrama i NVDA Remote.
