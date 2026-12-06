# AuthWay: analiza i wstępny plan

Stan: szkic z 2026-11-29, uzupełniony 2026-12-01 o analizę "na czym budować", grupy i podjęte decyzje (sekcja "Decyzje").

## Cel

AuthWay to biblioteka Way, którą podłącza się do istniejącej aplikacji ASP.NET Core, tak jak ConfigWay. Łączy dwie rzeczy:

1. Zarządzanie tożsamością w aplikacji: użytkownicy, role, uprawnienia, sesje, dziennik zdarzeń bezpieczeństwa, panel administracyjny i strony konta dla użytkownika końcowego. Fundamentem jest ASP.NET Core Identity, AuthWay go rozszerza, a nie zastępuje.
2. Opcjonalnie serwer OIDC/OAuth2 na OpenIddict: logowanie jednokrotne dla innych aplikacji, SPA i API, z panelem do zarządzania klientami, zakresami i kluczami.

Część 1 ma sens sama. Część 2 zawsze wymaga części 1.

```csharp
builder.AddAuthWay<AppUser>(x =>
{
    x.UseIdentity<AppDbContext>();          // istniejący Identity aplikacji
    x.AddPermissions<Permissions>();        // uprawnienia zdefiniowane w kodzie
    x.AddAccountPages();                    // logowanie, rejestracja, 2FA, profil
    x.AddUiEditor();                        // panel w Way.Shell
    x.UsePostgreSql(connectionString);      // tabele AuthWay
    // x.AddServer(s => ...);               // opcjonalnie serwer OIDC (faza 3)
});

app.UseAuthWay();                           // /account dla użytkowników, /auth w panelu
```

## Luka na rynku

- ASP.NET Core Identity: solidny fundament, ale bez panelu, bez grup, bez modelu uprawnień, bez listy sesji i dziennika, a `MapIdentityApi` nie obsługuje nawet ról.
- OpenIddict: dojrzały protokół, zero UI.
- Duende IdentityServer i jego panel: płatne.
- ABP (moduł Identity i OpenIddict): pełny zakres, ale wymaga przejścia na cały framework ABP.
- Keycloak, Authentik, Zitadel: osobne serwery spoza .NET, ciężkie dla małych aplikacji.
- VisuAuth 0.2: sam panel do Identity, wczesna wersja, bez uprawnień i sesji.

AuthWay wyróżnia się tym, co cała rodzina: podłącza się do istniejącej aplikacji, ma wspólny panel `/admin` z Way.Shell, MCP dla agentów, Postgres i SQL Server, działa na produkcji i współpracuje z innymi Way. Konkurencję trzeba jeszcze raz sprawdzić przed startem.

## Na czym budować (analiza 2026-12-01)

Dwie niezależne decyzje: na czym oprzeć użytkowników (warstwa tożsamości) i na czym oprzeć serwer tokenów (warstwa protokołu).

### Warstwa tożsamości: ASP.NET Core Identity czy własny model

| | A. Rozszerzyć Identity | B. Własny model od podstaw |
|---|---|---|
| Hashowanie haseł, migracja formatu hasha | gotowe (PBKDF2, `PasswordHasher` z wersjonowaniem) | do napisania, łatwo o błąd |
| Blokady, SecurityStamp, tokeny email i resetu | gotowe | do napisania |
| 2FA: TOTP, kody odzyskiwania | gotowe | do napisania |
| Passkeys (WebAuthn) | wbudowane od .NET 10 (tabela `AspNetUserPasskeys`) | potrzebny fido2-net-lib i własna integracja |
| Logowania zewnętrzne | gotowe (`AspNetUserLogins` + handlery ASP.NET) | do napisania warstwa łączenia kont |
| Istniejące aplikacje | działają bez migracji danych | wymagają migracji użytkowników i haseł |
| Poprawki bezpieczeństwa | wydaje Microsoft | na nas |
| Schemat bazy | stary (`AspNet*`), bez uprawnień, sesji i dziennika | czysty, z uprawnieniami i sesjami od początku |
| API | rozwlekłe (`UserManager`, generyki `TUser`, `TKey`) | własne, proste |

Wniosek: A, ale z własną fasadą. Identity zostaje silnikiem (hasła, tokeny, 2FA, passkeys, logowania zewnętrzne), AuthWay dokłada to, czego Identity nie ma (uprawnienia, sesje, dziennik, panel, strony konta) i własne, prostsze API (`IAuthWayUsers` nad `UserManager`). Wariant B przenosi na nas najbardziej wrażliwą kryptograficznie część i łamie główną zasadę rodziny, czyli podłączenie do istniejącej aplikacji. Zysk z czystego schematu nie jest tego wart.

Szczegóły wariantu A:
- rejestracja przez `AddIdentityCore` i jawne dołożenie potrzebnych usług, a nie `AddIdentity`, żeby nie nadpisywać schematów uwierzytelniania aplikacji
- AuthWay nie zakłada konkretnego store'a: korzysta z `IUserStore` aplikacji (zwykle EF), więc działa też z niestandardowymi store'ami, o ile implementują potrzebne interfejsy; brak interfejsu wyłącza funkcję w panelu zamiast rzucać wyjątkiem
- tryb dla nowych aplikacji (`AddAuthWay(x => ...)` bez typów): AuthWay sam dostarcza `AuthWayUser` i tabele Identity w schemacie `authway`, żeby start od zera był jednym wywołaniem

Co piszemy sami, a co bierzemy:

| Obszar | Źródło |
|---|---|
| hasła, tokeny, TOTP, passkeys, logowania zewnętrzne | ASP.NET Core Identity |
| uprawnienia, polityki `perm:*`, cache i unieważnianie | AuthWay |
| sesje po stronie serwera (`ITicketStore`) | AuthWay |
| dziennik zdarzeń bezpieczeństwa | AuthWay (później ewentualnie przez AuditWay) |
| panel, strony konta, maile | AuthWay |
| protokół OIDC/OAuth2 | OpenIddict (niżej) |

### Warstwa protokołu: na czym serwer OIDC

| Opcja | Licencja | Za | Przeciw |
|---|---|---|---|
| OpenIddict | Apache 2.0 | dojrzały, aktywny (7.2 z `net10.0`, listopad 2025), używany przez ABP, celowo niskopoziomowy, więc nie koliduje z naszym UI | jeden główny opiekun, zmiany łamiące co wersję główną, sami piszemy endpointy authorize/consent/logout |
| Duende IdentityServer | komercyjna, darmowa tylko dla małych firm, osobna licencja na redystrybucję | najbogatszy funkcjonalnie, wsparcie | biblioteka open source nie może go wbudować bez narzucania licencji użytkownikom; odpada |
| Abblix OIDC Server | własnościowa, kod tylko do wglądu | certyfikat OpenID dla 1.x i 2.x, back-channel logout, DPoP, rejestracja klientów | zakaz rozpowszechniania, opłata dla firm od 1 mln USD, 3.x tylko dla .NET 11; odpada (sprawdzone 2026-12-03) |
| własna implementacja | nasza | pełna kontrola | PKCE, rotacja refresh tokenów, klucze, discovery, introspekcja, testy zgodności; ogromna powierzchnia błędów bezpieczeństwa; odpada |
| `MapIdentityApi` z .NET | MIT | wbudowane | to nie jest OIDC, tokeny nieprzezroczyste, brak klientów i zakresów; nie spełnia celu |

Wniosek: OpenIddict, ukryty za cienką warstwą AuthWay (klienci, zakresy, klucze i zgody widziane przez nasze kontrakty), tabele OpenIddict w schemacie `authway`. Wymiana silnika w przyszłości ma dotykać tylko `Kododo.AuthWay.Server`. Potwierdzone 2026-12-03 po porównaniu z Abblix. Najniższa wersja to 7.10 (poprawki bezpieczeństwa).

### Konsekwencja dla kolejności

Skoro obie warstwy opierają się na gotowych silnikach, wartość AuthWay leży w tym, czego one nie mają: uprawnienia, sesje, dziennik, panel, strony konta i gotowe ekrany serwera OIDC. Kolejność faz zostaje bez zmian. Gdyby priorytetem miało być szybkie SSO dla własnych aplikacji (Way.Shell, Polyglot, Showcase), fazę 3 można przesunąć przed fazę 2, bo serwer i tak potrzebuje stron logowania, więc minimalne strony konta powstałyby razem z nim.

## Paczki

| Paczka | Zawartość | Faza |
|---|---|---|
| `Kododo.AuthWay.Core` | abstrakcje: uprawnienia, grupy, sesje, zdarzenia, kontrakty store'ów | 1 |
| `Kododo.AuthWay` | rejestracja DI, integracja z Identity, handler uprawnień, magazyn sesji, dziennik | 1 |
| `Kododo.AuthWay.UI` | moduł panelu w Way.Shell | 1 |
| `Kododo.AuthWay.PostgreSQL` | tabele AuthWay i migracje dla Postgres | 1 |
| `Kododo.AuthWay.SqlServer` | tabele AuthWay i migracje dla SQL Server | 1 |
| `Kododo.AuthWay.Account` | strony konta dla użytkownika końcowego | 2 |
| `Kododo.AuthWay.Server` | serwer OIDC na OpenIddict, panel klientów i zakresów | 3 |
| `Kododo.AuthWay.Client` | podłączenie aplikacji klienckiej do AuthWay.Server jednym wywołaniem | 3 |

Część z `Server` i `Account` może trafić do jednej paczki, jeśli podział okaże się sztuczny.

## Funkcje

### Faza 1: zarządzanie tożsamością (MVP)

Użytkownicy
- lista z wyszukiwaniem, filtrami (zablokowani, niepotwierdzony email, z 2FA, rola) i stronicowaniem
- szczegóły: dane, role, uprawnienia wynikowe, claimy, logowania zewnętrzne, sesje, historia zdarzeń
- tworzenie konta i zaproszenie emailem (link do ustawienia hasła)
- blokowanie i odblokowanie, z datą końca blokady i powodem
- wysłanie linku resetu hasła i ponowne wysłanie potwierdzenia emaila
- wyłączenie 2FA i reset kluczy (np. po zgubieniu telefonu)
- usunięcie konta z potwierdzeniem
- kolumny i pola własne z `TUser` (np. `FirstName`, `Department`) wyświetlane automatycznie, podobnie jak pola w ConfigWay

Role i uprawnienia
- role: tworzenie, edycja, usuwanie, przypisanie użytkowników
- uprawnienia definiowane w kodzie (klasa ze stałymi albo builder), pogrupowane i z opisami
- przypisanie uprawnień do ról w panelu (macierz rola × uprawnienie)
- autoryzacja: `RequirePermission("orders.edit")` na endpointach, `[Authorize(Policy = "perm:orders.edit")]` przez własny `IAuthorizationPolicyProvider`, `IPermissionChecker` w kodzie
- uprawnienia liczone po stronie serwera z cache i unieważnianiem przy zmianie, a nie wpisywane do ciasteczka (rozmiar, nieaktualne dane)
- uprawnienia innych Way (np. `configway.edit`, `runway.retry`) rejestrowane automatycznie, więc dostęp do całego `/admin` konfiguruje się w jednym miejscu

Grupy

Identity nie ma grup, ma tylko użytkowników, płaskie role i claimy. AuthWay dokłada grupy jako drzewo:
- podział pojęć: uprawnienie to co można zrobić (w kodzie), rola to zestaw uprawnień, grupa to zestaw ludzi (dział, oddział, zespół)
- grupy tworzą drzewo (`ParentId`), członek podgrupy dziedziczy role wszystkich grup nadrzędnych, tak jak w Keycloaku
- użytkownik może należeć do wielu grup; uprawnienia wynikowe to suma z ról bezpośrednich i ról z grup (z przodkami)
- wyjaśnienie pochodzenia uprawnienia w panelu i MCP, np. „orders.edit z roli Księgowy przez grupę Finanse > Gdańsk”
- role z grup trafiają też jako claimy roli (`IClaimsTransformation`), więc istniejące `[Authorize(Roles = "...")]` i `User.IsInRole` działają bez zmian w aplikacji
- panel: drzewo grup z przeciąganiem, członkowie, role grupy, przenoszenie poddrzewa, usunięcie z wyborem (przenieść dzieci wyżej albo usunąć)
- zabezpieczenia: brak cykli przy przenoszeniu, limit głębokości z konfiguracji, cache uprawnień unieważniany przy każdej zmianie w drzewie, członkostwie i rolach grupy
- model danych: `authway.Groups` (Id, ParentId, Name, Description, Path), `authway.GroupMembers`, `authway.GroupRoles`; kolumna `Path` (materializowana ścieżka) pozwala pobrać przodków i poddrzewo jednym zapytaniem w Postgres i SQL Server
- zdarzenia w dzienniku: utworzenie, przeniesienie i usunięcie grupy, zmiany członków i ról
- administrator grupy, zrobione 2026-12-03: kolumna `IsAdmin` w `GroupMembers`, nadawany w panelu na stronie grupy, strona `/my-groups` (`UseAuthWayGroups`) z własnym API. Dodaje, przenosi i usuwa członków swojej grupy i podgrup. Nie zmienia własnego członkostwa, innych administratorów ani grup, których role dają wszystkie uprawnienia. Przed każdą zmianą potwierdza, kim jest
- później: claim `groups` w tokenach serwera OIDC (faza 3), synchronizacja grup z LDAP/Entra ID

Grupy to nie organizacje. Grupa porządkuje ludzi w jednej przestrzeni, organizacja (multi-tenancy) izoluje dane i zostaje w planie na później, razem z TenantWay.

Sesje
- magazyn sesji po stronie serwera (`ITicketStore` dla ciasteczek): lista aktywnych sesji użytkownika z urządzeniem, IP i czasem
- unieważnienie pojedynczej sesji i wylogowanie ze wszystkich urządzeń, działające od razu (domyślny Identity czeka do 30 minut na walidację SecurityStamp)
- tryb opcjonalny: bez niego AuthWay działa na zwykłych ciasteczkach Identity

Dziennik zdarzeń bezpieczeństwa
- logowanie udane i nieudane, blokada, zmiana hasła, 2FA, zmiana ról i uprawnień, działania administratora (kto, komu, co)
- przegląd w panelu globalnie i per użytkownik, retencja konfigurowalna
- zdarzenia przekazywane też do `ILogger` i jako metryki (MonitorWay)

Pierwszy administrator
- konfiguracja (`x.SeedAdmin(email)`) albo jednorazowy link w logu przy pierwszym starcie
- bez tego nie da się bezpiecznie wejść do panelu na produkcji, więc to część MVP

MCP (tylko odczyt w fazie 1)
- wyszukanie użytkownika, jego role, uprawnienia i ostatnie zdarzenia
- „dlaczego użytkownik X nie ma dostępu do Y”: uprawnienia wynikowe z wyjaśnieniem, z której roli pochodzą
- bez haseł, tokenów i danych 2FA

### Faza 2: strony konta dla użytkownika końcowego

- logowanie, wylogowanie, rejestracja (włączana opcją), potwierdzenie emaila
- zapomniane hasło i reset
- 2FA: TOTP z kodem QR, kody odzyskiwania, wymuszanie 2FA dla ról
- passkeys (Identity w .NET 10 ma je wbudowane)
- logowania zewnętrzne (Google, Microsoft, GitHub), łączenie i odłączanie kont
- profil: zmiana emaila, hasła, telefonu, własne sesje z możliwością wylogowania
- dane osobowe: pobranie i usunięcie konta (RODO)
- wygląd: logo, kolory, tytuł z konfiguracji, a całe strony podmienialne w aplikacji
- teksty przez CultureWay (jeśli jest podłączony) albo zasoby wbudowane, minimum PL i EN
- wysyłka maili przez `IEmailSender<TUser>` z aplikacji, szablony podmienialne
- w panelu: impersonacja („zaloguj jako”) z zapisem w dzienniku i widocznym paskiem, ponowne potwierdzenie hasła przed operacjami niebezpiecznymi

### Faza 3: serwer OIDC (AuthWay.Server)

- OpenIddict ukryty za własną warstwą (ryzyko jednego opiekuna i częstych wersji głównych)
- przepływy: authorization code z PKCE, client credentials, refresh tokeny; bez implicit i password
- endpointy: discovery, authorize, token, userinfo, revocation, introspection, end session
- ekran zgody (consent) z zapamiętaniem decyzji
- panel: klienci (redirect URI, sekrety, dozwolone przepływy i zakresy), zakresy i zasoby API, aktywne tokeny i zgody z możliwością odwołania
- klucze podpisu: generowanie, rotacja z okresem przejściowym, przechowywanie w bazie z Data Protection
- `AuthWay.Client`: aplikacja kliencka podłącza się jednym wywołaniem, a Way.Shell może logować przez AuthWay (SSO dla wielu aplikacji i paneli)
- dogfooding: Polyglot zamiast Keycloaka w przykładach

### Później (poza planem v1)

- organizacje i zespoły (multi-tenancy), zaproszenia do organizacji; do decyzji razem z TenantWay
- klucze API (pomysł ApiKeyWay może być częścią AuthWay)
- federacja z zewnętrznym OIDC i SAML, LDAP/AD, SCIM
- samodzielny obraz Docker jako „lekki Keycloak w .NET”

## Integracja z rodziną

| Way | Co daje |
|---|---|
| Way.Shell | AuthWay jako źródło logowania i uprawnień dla `/admin`, lista Way wg uprawnień |
| ConfigWay | polityka haseł, blokady, rejestracja i 2FA jako opcje edytowalne w działającej aplikacji |
| CultureWay | tłumaczenia stron konta i maili |
| MonitorWay | metryki logowań i blokad, ślad zdarzeń bezpieczeństwa |
| RunWay | czyszczenie wygasłych sesji i tokenów, wysyłka maili z ponowieniami |

Każda integracja jest opcjonalna: AuthWay działa bez pozostałych Way, poza panelem, który wymaga Way.Shell jak w każdym Way.

## Decyzje

Podjęte 2026-12-01:

1. Model danych: oba tryby od MVP. Tryb istniejący: tabele Identity zostają w `DbContext` aplikacji (AuthWay używa `UserManager` i `RoleManager`). Tryb zarządzany (`AddAuthWay(x => ...)` bez typów, zamiast planowanego `UseManagedIdentity()`): AuthWay sam dostarcza `AuthWayUser` i tabele Identity w schemacie `authway`. W obu trybach własne tabele AuthWay (uprawnienia, grupy, sesje, dziennik, później OIDC) są w osobnym kontekście i schemacie `authway`, z migracjami w paczkach Postgres i SQL Server, jak w ConfigWay.
2. Typy generyczne: `AddAuthWay<TUser, TKey>` z dowolnym kluczem (`string`, `Guid`, `int`). Tabele AuthWay używają tego samego typu klucza co użytkownik. Skrót `AddAuthWay<TUser>` dla domyślnego klucza `string`, a `AddAuthWay<TUser, TRole, TKey>` dla własnego typu roli.
3. Strony konta: Razor Pages w Razor Class Library, renderowane na serwerze, podmienialne w aplikacji. Panel administracyjny zostaje SPA w Way.Shell.
4. Uprawnienia dla API za AuthWay.Server (decyzja 2026-12-03): trzy tryby, domyślny w kodzie, dla pojedynczego API własny (docelowo w panelu).
   - Serwer (domyślny): token ma tożsamość i role, API pyta serwer o uprawnienia i krótko pamięta odpowiedź.
   - Token: uprawnienia w tokenie, zmiana działa po jego wygaśnięciu.
   - Bez uprawnień: API decyduje samo.
   - Stałe zasady: token ma uprawnienia tylko jednego API; gdy serwer nie odpowiada i nie ma ważnej zapamiętanej odpowiedzi, dostęp jest odmawiany; tryb wybiera serwer, API czyta go z podpisanego tokenu; sprawdzanie w kodzie API jest takie samo w trybach Serwer i Token. Token dostępu domyślnie na 5 minut.
   W aplikacjach z ciasteczkami uprawnienia liczone na serwerze.
5. MCP: w v1 tylko odczyt. Zapis rozważyć po 1.0.
6. Nazwa: AuthWay. `Kododo.AuthWay` i `Kododo.AuthWay.Core` wolne na NuGet (sprawdzone 2026-12-01), nazwę repo sprawdzić przy zakładaniu.
7. Kolejność faz: strony konta (faza 2) przed serwerem OIDC (faza 3).
8. Grupy: drzewo, dziedziczenie ról wyłącznie addytywne (podgrupa nie może wyłączyć ról odziedziczonych). Administrator grupy po fazie 1.
9. Migracje a dowolny `TKey`: migracje i snapshot modelu pisane ręcznie jako klasy generyczne (`Init<TKey>`, `AuthWayModelSnapshot<TKey>`) w paczkach PostgreSQL i SqlServer, domykane typem klucza przez własny `IMigrationsAssembly` (`GenericMigrationsAssembly`). Prototyp 2026-12-01 działa, szczegóły niżej.
10. Silnik OIDC: OpenIddict (decyzja 2026-12-03). Etapy kroku 4: paczka Server z tabelami i kluczami; przepływy; ekran zgody i połączone aplikacje; panel; wylogowanie innych aplikacji; testy zgodności OpenID przed 1.0. Osobno paczka Client.

Do rozstrzygnięcia później:
- przed startem: odświeżenie przeglądu konkurencji

## Migracje (prototyp 2026-12-01)

- `AuthWayDbContext<TKey>` w paczce głównej, tabele w schemacie `authway`, własna tabela historii migracji `authway.__EFMigrationsHistory`, więc nie miesza się z migracjami aplikacji.
- Paczki bazodanowe wywołują `UseDatabase`, który rejestruje kontekst z `GenericMigrationsAssembly` i usługę migrującą przy starcie aplikacji.
- Kolumna `UserId` nie ma podanego typu, dostawca dobiera go do `TKey` (Postgres: `text`, `uuid`, `integer`; SQL Server: `nvarchar(450)`, `uniqueidentifier`, `int`). Na SQL Server klucz `string` dostaje jawnie `maxLength: 450`, bo bez tego byłby `nvarchar(max)`, którego nie da się indeksować.
- Testy bez bazy: snapshot zgodny z modelem dla `string`, `Guid`, `int`, `long` (EF i tak odmawia migracji przy rozjeździe), skrypt SQL z właściwym typem kolumny, wyszukiwanie migracji po id i nazwie. Sprawdzone, że zmiana modelu bez zmiany snapshotu wywala test.
- Testy na prawdziwych bazach (Testcontainers, PostgreSQL 17 i SQL Server 2022): migracja dla trzech typów klucza, zapis i odczyt grup z przodkami po ścieżce, ponowna migracja bez zmian.
- Dodanie migracji: zmiana w `AuthWayDbContext`, potem w każdej paczce bazodanowej nowa klasa `Xxx<TKey>` z atrybutami `[DbContext(typeof(AuthWayDbContext<>))]` i `[Migration("...")]` oraz ta sama zmiana w `AuthWayModelSnapshot<TKey>`. Szkic można wygenerować `dotnet ef migrations add` na kontekście z kluczem `string` i przepisać na generyczny.
- Koszt: migracje pisane ręcznie, ale testy snapshotu pilnują zgodności z modelem.

## Ryzyka

- Bezpieczeństwo: błąd w AuthWay to podatność w każdej aplikacji, która go używa. Potrzebne testy przepływów (także e2e), przegląd bezpieczeństwa przed 1.0 i polityka zgłaszania podatności (`SECURITY.md`).
- Zakres: faza 1 sama jest duża. Wydawać wersje 0.x po każdej fazie.
- Zależność od OpenIddict w fazie 3: ukryć za własną warstwą, sprawdzać zgodność z 8.x.
- Zgodność z istniejącymi aplikacjami: własne `TUser`, własne `DbContext`, istniejące role i claimy muszą działać bez migracji danych.

## Proponowana kolejność

1. Szkielet repo według wzoru ConfigWay (Core, główna paczka, UI, Postgres, SQL Server, Demo, testy). Zrobione 2026-12-01: `AddAuthWay<TUser, TKey>`, pusty moduł panelu w Way.Shell, demo, testy, CI; bez e2e, deploy i publikacji NuGet.
2. Integracja z Identity w obu trybach, panel użytkowników i ról (bez uprawnień), demo na kododo.dev. Zrobione 2026-12-01 poza wdrożeniem demo: tryb istniejący `AddAuthWay<TUser>`, `<TUser, TKey>`, `<TUser, TRole, TKey>`; tryb zarządzany to `AddAuthWay(x => ...)` bez typów (`AuthWayUser`, `AuthWayRole`, klucz `Guid`, tabele Identity w `authway`, migracje z `dotnet ef`, schemat Identity v3 z passkeys); panel: lista z wyszukiwaniem, filtrami i stronicowaniem, szczegóły z polami aplikacji, tworzenie, edycja, blokada, role, usuwanie, role z liczbą użytkowników; demo z własnym `AppUser` na PostgreSQL; testy API, testy na prawdziwych bazach i scenariusze Playwright.
3. Uprawnienia, grupy (drzewo) i integracja z Way.Shell (dostęp do `/admin`). Zrobione 2026-12-02 lokalnie: `AddPermissions`, `RequirePermission`, polityki `perm:*`, `IPermissionChecker`, cache z unieważnianiem, `GrantAllPermissionsTo`, drzewo grup z dziedziczeniem ról, role z grup jako claimy, strony Uprawnienia i Grupy w panelu, pochodzenie uprawnień na stronie użytkownika, migracja `Access`. Uprawnienia użyte na endpointach trafiają do panelu same, więc `app.UseConfigWay().RequirePermission("configway")` wystarcza i Way.Shell nie wymagał zmian. Niezrobione: pierwszy administrator (`SeedAdmin` albo jednorazowy link), bo link wymaga stron konta; osobne uprawnienia do podglądu i edycji w panelu AuthWay (teraz wejście do panelu to pełna administracja).
4. Sesje po stronie serwera i dziennik zdarzeń. Wydanie 0.1. Zrobione 2026-12-02 lokalnie, bez wydania: `AddSessions` (magazyn biletów ciasteczka w bazie, w bazie tylko skrót klucza, nowy klucz przy logowaniu innego użytkownika), `IUserSessions`, lista i kończenie sesji w panelu, `ISecurityEvents` z zapisem do bazy, `ILogger` i metryki, strona Zdarzenia i historia użytkownika, retencja, migracja `Sessions`. Logowania zapisuje dekorator `IAuthenticationService`, nieudane próby i zmiany kont podklasy `SignInManager` i `UserManager` (gdy aplikacja nie ma własnych). Niezrobione: nieudane logowania z zewnętrznych dostawców, MCP tylko do odczytu.
5. Strony konta (faza 2). Wydanie 0.2. Zrobione 2026-12-02 lokalnie, bez wydania: paczka `AuthWay.Account` (Razor Pages, PL i EN), logowanie, rejestracja, potwierdzenie i zmiana emaila, reset hasła, 2FA z wymuszaniem dla ról, passkeys, logowania zewnętrzne, profil, sesje, dane osobowe, pierwszy administrator z linku w logu, w panelu linki do hasła, potwierdzenie emaila i wyłączenie 2FA. Zrobione 2026-12-03 lokalnie: wejście na cudze konto, ponowne hasło lub klucz w panelu, tryb tylko do podglądu, strona ustawień logowania (tabela Settings, migracja w obu bazach). Krok 3 zrobiony 2026-12-03 lokalnie: maile w nowym wyglądzie (przez `IEmailSender`), mail o nowym urządzeniu i o zmianie zabezpieczeń, „To nie ja”, zaproszenie. Niezrobione: kody 2FA emailem i SMS-em, testy logowań zewnętrznych z prawdziwym dostawcą.
6. Serwer OIDC (faza 3). Wydanie 0.3, a po przeglądzie bezpieczeństwa 1.0. Zrobione 2026-12-03 lokalnie: paczka `AuthWay.Server` (tabele w osobnym kontekście, migracje w obu bazach, wymiana kluczy), kod z PKCE, odświeżanie, aplikacja do aplikacji, trzy tryby uprawnień (na razie ustawiane w kodzie), klienci z kodu bez pytania o zgodę, `/connect/permissions`. Bez PAR i CORS. Punkt 3 zrobiony 2026-12-03 lokalnie: `RequireConsent`, ekran zgody `/account/consent`, lista i cofanie dostępu `/account/apps`. Punkt 4 zrobiony 2026-12-03 lokalnie: panel aplikacji, API i kluczy (`IServerAdmin`, tabela `ServerApis`, kilka sekretów na aplikację, wyłączanie). Punkt 5 zrobiony 2026-12-03 lokalnie: wylogowanie innych aplikacji (back-channel logout, `ServerLogout`, tabele `ServerSessions` i `ServerLogouts`, kolejka z ponawianiem, `sid` od zalogowania do wylogowania). Bez front-channel. Punkt 6 zrobiony 2026-12-03 lokalnie: paczka `AuthWay.Client` (`AddAuthWayApi`, `AddAuthWaySignIn`, `MapAuthWaySignIn`; odbiór wylogowania, odnawianie tokenu, uprawnienia w trzech trybach; `RequirePermission` przeniesione do `AuthWay.Core`). Punkt 7 zrobiony 2026-12-03 lokalnie: CORS (`ServerCors`) dla aplikacji bez sekretu, z adresów powrotu, bez ustawień. Testy zgodności zrobione 2026-12-03 lokalnie (`conformance/`, wyniki w jego README): `RequirePkce` na aplikację, strona błędu `/account/request-error`, wylogowanie odrzuca zły `id_token_hint`. Jeden znany błąd w planie formpost. Krok 4 skończony. Zrobione 2026-12-04 lokalnie: role aplikacji bez użytkownika (client credentials) w kodzie (`ServerClient.Roles`) i w panelu (`SetAppRoles`), uprawnienia z ról w obu trybach, bez ról ze wszystkimi uprawnieniami, bez grup (grupy są dla ludzi).
