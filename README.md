# Kierownik

Kierownik odbiera polecenia z prywatnego czatu Telegram i obsługuje komputer z Windows. Ma ikonę w zasobniku, skrót na pulpicie i wpis w „Programy i funkcje”. Usługa „Kierownik” startuje wraz z systemem, a ikona pojawia się po zalogowaniu. Instalator 1.0.3 zawiera lokalne Bot API i wymaga [.NET Desktop Runtime 10 dla Windows x64](https://dotnet.microsoft.com/download/dotnet/10.0).

## Pobieranie

- [Pobierz instalator Kierownik 1.0.2 dla Windows x64](https://github.com/proszczok2002/Kierownik/releases/download/v1.0.2/Kierownik-1.0.2-Setup-x64.exe)
- [Sprawdź sumę SHA-256 instalatora](https://github.com/proszczok2002/Kierownik/releases/download/v1.0.2/Kierownik-1.0.2-Setup-x64.sha256)
- [Zobacz najnowsze wydanie](https://github.com/proszczok2002/Kierownik/releases/latest)

Kierownik jest dostępny do pobrania i używania do obsługi własnych komputerów.

## Pierwsze uruchomienie

1. Uruchom instalator jako administrator. Po instalacji otwórz „Kierownik” z pulpitu lub użyj Windows+B i otwórz menu ikony Kierownika. Wybierz „Ustawienia”.
2. W zakładce „Ogólne” wklej token bota z BotFather i wpisz dodatni identyfikator swojego prywatnego czatu. Kierownik wymaga zgodności identyfikatora czatu i nadawcy. Użyj osobnego tokena dla Kierownika.
3. W zakładce „Telegram” wybierz jeden z trzech trybów. W zakładce „Pliki” wybierz osobny folder wymiany i ewentualnie zmień limit transferu. Zaznacz żądane opcje w zakładce „Windows”.
4. Zaznacz „Odbieraj polecenia przez Telegram”, zapisz ustawienia i w prywatnym czacie z botem wpisz /start, a potem /status. Stan połączenia i dziennik znajdziesz w menu ikony zasobnika.

## Wybór Bot API

- **Publiczne API Telegrama** używa api.telegram.org. Wystarczy token. Telegram ogranicza odbiór do 20 MB, a wysyłkę do 50 MB.
- **Lokalne API uruchamiane przez Kierownika** używa dołączonego serwera Telegram Bot API 10.5.1. Wpisz API ID i API hash z my.telegram.org. Domyślny port to 8087, a nasłuch działa wyłącznie na 127.0.0.1. Jeśli port jest zajęty, wybierz inny. Ustawienie limitu transferu Kierownika zaczyna się od 256 MB i można je podnieść do 2000 MB.
- **Istniejący serwer Bot API** wymaga adresu, np. http://127.0.0.1:8087 lub adresu HTTPS zdalnego serwera. Korzystaj z zaufanego API. Proces obsługujący wskazany port HTTP otrzymuje token i dostarcza aktualizacje. Jeśli istniejący serwer zwraca ścieżki bezwzględne, musi pracować na tym samym Windowsie, a w ustawieniach wpisz katalog, pod którym zwraca pliki. Dla zdalnego API Kierownik pobiera pliki ze ścieżkami względnymi przez API. Ścieżki udziałów SMB są niedostępne dla transferów.

Jeśli bot pracował już na publicznym API i przenosisz go do lokalnego, zatrzymaj poprzedniego klienta. Gdy poprzednim klientem był Kierownik, wyłącz odbieranie poleceń, zapisz i otwórz ustawienia ponownie. Wybierz lokalny tryb i użyj „Przenieś bota z publicznego API”. Po potwierdzeniu Telegrama włącz odbieranie poleceń i zapisz. Telegram blokuje powrót do publicznego API przez 10 minut od wylogowania. Jeśli bot już pracuje na innym lokalnym API, zatrzymaj jego poprzednią instancję zgodnie z instrukcją Telegrama. Kod 409 w dzienniku zwykle oznacza aktywny webhook albo drugiego klienta odbierającego aktualizacje tym samym tokenem.

## Komendy

- /start lub /pomoc pokazuje dostępne funkcje.
- /status podaje nazwę komputera, wersję Windows, czas ostatniego uruchomienia, czas pracy i pamięć RAM.
- /dyski pokazuje wolne miejsce na dyskach lokalnych.
- /diagnoza pokazuje wykryte procesy NVDA w sesjach Windows, wynik próby TCP do wskazanego serwera Remote oraz do pięciu ostatnich błędów i zdarzeń krytycznych z dziennika System z ostatnich 24 godzin.
- `/wylacz` wyłącza komputer po potwierdzeniu.
- `/wylaczpo 300` wyłącza komputer 300 sekund po potwierdzeniu.
- `/restart` uruchamia Windows ponownie po potwierdzeniu.
- `/restartpo 300` uruchamia Windows ponownie 300 sekund po potwierdzeniu.
- /nvda ponownie uruchamia wskazany nvda.exe w sesji wybranego konta Windows. Kierownik wybiera aktywną sesję, a gdy jej nie ma, jedną rozłączoną sesję RDP. Usługa zamyka wyłącznie proces NVDA z tej sesji należący do wskazanego konta. Nowa kopia startuje jako użytkownik. Żeby włączyć komendę, wskaż konto Windows i ścieżkę do nvda.exe.
- /pliki pokazuje nazwy i rozmiary plików z folderu wymiany. /pliki 2 otwiera drugą stronę.
- /pobierz nazwa.ext przesyła wskazany plik z folderu wymiany. Obowiązuje dokładna nazwa z /pliki.
- Dokument, zdjęcie, dźwięk lub film wysłany do bota trafi do folderu wymiany. Po zakończeniu albumu lub serii plików wysłanych jeden po drugim dostaniesz jedną zbiorczą wiadomość z wynikami. Zdjęcie w pełnej jakości wyślij jako plik. Jeśli plik o danej nazwie już istnieje, Kierownik dopisze numer do nowego pliku.

Wyłączenie komputera, restart Windows i restart NVDA są początkowo wyłączone. Włącz potrzebne opcje w **Ustawienia → Windows**. Wyłączenie oraz restart komputera wymagają odpowiedzi „tak” w ciągu 90 sekund. Odpowiedź „nie” anuluje oczekujące potwierdzenie. Komendy `/wylaczpo` i `/restartpo` przyjmują całkowitą liczbę sekund od 1 do 315360000. Windows odlicza czas i może zaczekać na zapisanie otwartych dokumentów. Podczas odliczania możesz anulować operację lokalnie w Windows poleceniem `shutdown /a`. Po restarcie Kierownik powiadomi Cię w Telegramie, gdy odzyska połączenie.

Kierownik pomija polecenia starsze niż 10 minut, aktualizacje z grup i wiadomości innych użytkowników. Właściciel może przekazywać pliki z Telegrama. Polecenia sterujące wpisuje bezpośrednio w czacie. Przerwane polecenie trzeba ponowić w Telegramie.

## Obsługa lokalna

W zasobniku są „Stan usługi”, „Pokaż log na żywo”, „Ustawienia”, „Uruchom ponownie bota”, „Zatrzymaj usługę bota”, „Instrukcja” i „Zakończ ikonę zasobnika”. Samo zamknięcie ikony pozostawia usługę włączoną. Edycja ustawień, podgląd dziennika i sterowanie usługą wymagają uprawnień administratora Windows.

Ustawienia programu są w %ProgramFiles%\Kierownik\dane\ustawienia.json, zwykle C:\Program Files\Kierownik\dane\ustawienia.json. W tym folderze są też logi i dane lokalnego Bot API. Dostęp mają administratorzy i SYSTEM. Sekrety chroni Windows DPAPI. Deinstalacja usuwa usługę, skróty i autostart, a dane i przesłane pliki zostają na dysku. Możesz zainstalować ponownie, aby odzyskać konfigurację na tym samym komputerze.

## Diagnostyka i alerty dyskowe

W zakładce „Diagnostyka” możesz wpisać adres serwera NVDA Remote. Gdy nie wpiszesz portu, Kierownik użyje 6837. Próba TCP sprawdza, czy port odpowiada. Stan połączenia NVDA Remote sprawdzisz po stronie klienta.

Zaznacz dyski klawiszem Spacja i ustaw wspólny próg wolnego miejsca w GiB. Kierownik sprawdza dyski w tle, mniej więcej raz na minutę. Bot pisze raz po spadku poniżej progu i ponownie, gdy wolna przestrzeń osiągnie próg. Po restarcie Kierownik pamięta zgłoszone ostrzeżenia. Domyślny próg to 10 GiB. Alerty włączają się po zaznaczeniu co najmniej jednego dysku.

## Profile NVDA i ponowne połączenie Remote

Kierownik prosi NVDA o zwykłe zamknięcie i daje mu czas na zapis ustawień zgodnie z preferencjami NVDA. Gdy NVDA jest zawieszone, usługa wymusza zamknięcie. Nowy proces wczytuje ostatni zapis konfiguracji i dostępne profile wybranego użytkownika. Jeśli używasz własnego folderu przez -c, wpisz ten sam folder w zakładce „Windows”. Domyślną konfigurację kopii zainstalowanej i przenośnej wybiera samo NVDA. Aktywny profil zależy od aplikacji, zapisanych wyzwalaczy i ustawień NVDA.

Na serwerze otwórz NVDA → Preferencje → Ustawienia → Dostęp zdalny. Włącz dostęp zdalny i „Automatycznie łącz po uruchomieniu NVDA”, wybierz „Zezwalaj na kontrolowanie tego komputera”, ustaw serwer i klucz, a potem zapisz konfigurację przez NVDA+Ctrl+C. Jeśli używasz starszego dodatku NVDA Remote lub TeleNVDA, ustaw jego opcję autopołączenia przy starcie i zapisz jej dane. Po restarcie NVDA podejmie próbę połączenia według tych ustawień. Połączenie rozpoczęte jednorazowo z menu wymaga autopołączenia albo kolejnego ręcznego połączenia. Potwierdzenie w Telegramie dotyczy uruchomienia procesu NVDA. Dostępność serwera Remote i stan połączenia sprawdzisz po stronie klienta.

## Dokumentacja

- [Budowa i testy ze źródeł](BUILDING.md)
- [Informacje o składnikach zewnętrznych i licencjach](THIRD_PARTY_NOTICES.md)
- [Telegram Bot API](https://core.telegram.org/bots/api)
- [Lokalne Bot API](https://github.com/tdlib/telegram-bot-api)
- [Sesje usług Windows](https://learn.microsoft.com/en-us/windows/win32/services/interactive-services)
- [Restart Windows](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/shutdown/)
- [Odczyt dziennika zdarzeń Windows](https://learn.microsoft.com/windows/win32/wes/consuming-events)
- [Instrukcja NVDA](https://download.nvaccess.org/releases/stable/documentation/en/userGuide.html)
