# Składniki zewnętrzne

- Kierownik wymaga zainstalowanego Windows Desktop Runtime 10. Warunki dotyczące środowiska i dystrybuowanych bibliotek .NET opisano w katalogu [licenses](licenses/). Używane wersje określa [projekt aplikacji](src/Kierownik.csproj). Źródła są w repozytoriach [dotnet/runtime](https://github.com/dotnet/runtime), [dotnet/winforms](https://github.com/dotnet/winforms) i [dotnet/wpf](https://github.com/dotnet/wpf).
- Dołączony Bot API 10.5.1 dla Windows korzysta z [Telegram Bot API](https://github.com/tdlib/telegram-bot-api/tree/5df614c91dab8662cfbb24a501ec89949fdcfebb), [TDLib](https://github.com/tdlib/td/tree/f10611ee1f03f91ddae8185483a1ccfd3d664668), OpenSSL 3.5.7 i zlib 1.2.13. Licencje tych komponentów są w pakiecie Bot API i w podfolderze `telegram-api` po instalacji. Wersję i sumę pakietu określa [skrypt przygotowania Bot API](installer/Prepare-BotApi.ps1).
- Pakiet Bot API zawiera biblioteki Visual C++ Runtime. Zasady ich dystrybucji opisuje [dokumentacja Microsoft](https://learn.microsoft.com/en-us/visualstudio/releases/2022/redistribution).
- Instalator przygotowano za pomocą [Inno Setup](https://jrsoftware.org/isinfo.php).
