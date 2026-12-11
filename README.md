# Task Tracker

Етапи 1–6: модель даних, CRUD API, робота з файлами, інтеграції, JWT-автентифікація, захист API та інтерактивна вебпанель.

## Стек

- ASP.NET Core Web API, .NET 10
- Entity Framework Core 10
- SQLite для локальної бази даних (`tasktracker.db`)

## Модель даних

- `User` — ім'я, унікальна електронна адреса, хеш пароля та роль `Admin`, `ProjectManager` або `Member`.
- `Project` — назва, опис і власник-проєктний менеджер.
- `ProjectMember` — склад учасників проєкту, зв'язок багато-до-багатьох між проєктами й користувачами.
- `TaskItem` (таблиця `Tasks`) — назва, опис, статус `Todo` / `InProgress` / `Done`, пріоритет, виконавець, автор і термін. На першому етапі дошка є представленням задач проєкту, згрупованих за статусом.
- `Comment` — текст коментаря до задачі й автор.
- `Attachment` — метадані файлу та ключ об'єкта у файловому сховищі; сам файл у реляційній базі не зберігається.

Зв'язки й обмеження описані у `TaskTrackerDbContext`: унікальний email, складений ключ участі в проєкті, індекси для фільтрації задач та обмеження видалення для збереження посилальної цілісності. Часові поля зберігаються в UTC. Мітки, сповіщення, realtime, вебхуки та класифікація ШІ заплановані для наступних етапів.

## Запуск

З каталогу рішення (секрети задаються один раз на цій машині й не додаються до Git):

```powershell
dotnet restore
$rng = [Security.Cryptography.RandomNumberGenerator]::Create()
$keyBytes = New-Object byte[] 48
$rng.GetBytes($keyBytes)
$jwtKey = [Convert]::ToBase64String($keyBytes)
$rng.Dispose()
dotnet user-secrets set "Jwt:SigningKey" $jwtKey --project TaskTracker.Api
$adminEmail = Read-Host "Administrator email"
dotnet user-secrets set "Authentication:BootstrapAdmin:Email" $adminEmail --project TaskTracker.Api
$securePassword = Read-Host "Administrator password" -AsSecureString
$passwordPointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($securePassword)
try {
    $adminPassword = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($passwordPointer)
    dotnet user-secrets set "Authentication:BootstrapAdmin:Password" $adminPassword --project TaskTracker.Api
    if ($LASTEXITCODE -ne 0) { throw "Could not save the administrator password." }
} finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($passwordPointer)
    Remove-Variable adminPassword -ErrorAction SilentlyContinue
}
dotnet run --project TaskTracker.Api
```

Секрети зберігаються у локальному сховищі .NET User Secrets, а не у файлах репозиторію. Введіть власний email і пароль щонайменше з 12 символів у прихованому запиті. Якщо обліковий запис із цією адресою вже є без хешу пароля, запуск призначить йому роль адміністратора та встановить хеш; наявний хешований пароль не змінюється.

SQLite налаштований у `TaskTracker.Api/appsettings.json`. Під час запуску схема створюється та оновлюється через EF Core migrations. Для наявної бази попередньої версії застосунок одноразово реєструє сумісність із початковою міграцією, не видаляючи дані.

У середовищі Development Swagger UI доступний за адресою `http://localhost:5279/swagger`. Перелік маршрутів і контракти запитів/відповідей публікуються у `/swagger/v1/swagger.json`.

Для роботи з міграціями:

```powershell
dotnet tool restore
dotnet ef migrations list --project TaskTracker.Api
dotnet ef database update --project TaskTracker.Api
```

## CRUD API

Усі маршрути мають префікс `/api` і повертають JSON. Тіла запитів використовують назви полів з DTO; enum можна передавати рядком (наприклад, `"ProjectManager"`, `"InProgress"`, `"High"`). Для сутностей доступні `GET` списку, `GET /{id}`, `POST`, `PUT /{id}` та `DELETE /{id}`:

- `/api/users` — користувачі; адреса email зберігається в нижньому регістрі й має бути унікальною.
- `/api/projects` — проєкти; власником може бути `Admin` або `ProjectManager`.
- `/api/tasks` — задачі; фільтри: `?projectId={guid}` і `?status=InProgress`; пагінація: `?skip=0&take=20`; сортування: `?sortBy=title&sortOrder=asc`. Дозволені поля: `createdAtUtc`, `updatedAtUtc`, `dueAtUtc`, `title`, `status`, `priority`; напрямок — `asc` або `desc`.
- `/api/comments` — коментарі; фільтр списку: `?taskItemId={guid}`.
- `/api/attachments` — CRUD метаданих вкладень; фільтр списку: `?taskItemId={guid}`.
- `POST /api/tasks/{taskItemId}/attachments?uploadedByUserId={guid}`, `GET /api/attachments/{id}/file` — завантаження/читання фізичного файла.

Склад учасників керується маршрутами `GET/POST /api/projects/{projectId}/members` і `DELETE /api/projects/{projectId}/members/{userId}`. Автор задачі, виконавець, автор коментаря й завантажувач вкладення мають бути власником або учасником проєкту. Задачі мають належати наявному проєкту; коментарі й вкладення — наявній задачі.

Некоректні поля повертають `400` з `ValidationProblemDetails`, відсутні сутності — `404`, повторні/заборонені зміни зв'язків — `409` з `ProblemDetails`. Видалення проєкту каскадно видаляє його задачі, учасників, коментарі та метадані й локальні файли вкладень. Видалення користувача, який має захищені посилання, повертає `409`.

## Етап 3: документація, тести та інтерфейс

- Робочий вебінтерфейс: `http://localhost:5279/` після запуску. Керуйте командою та проєктами, додавайте учасників, створюйте й редагуйте задачі на дошці, залишайте коментарі та додавайте файли.
- Файли розміщуються у `TaskTracker.Api/uploads` (налаштування `FileStorage:RootPath`), граничний розмір — 10 MiB (`FileStorage:MaxFileSizeBytes`). Завантаження приймає тільки PNG/JPG/JPEG із відповідним MIME-типом і коректною сигнатурою зображення.
- API/інструкції: [API.md](API.md).
- Swagger UI описує всі API-маршрути, параметри, request body, відповіді та multipart-завантаження: `http://localhost:5279/swagger` у Development.
- EF Core migrations застосовуються автоматично під час запуску; початкова схема збережена в `TaskTracker.Api/Data/Migrations`.
- Автоматизовані інтеграційні тести з окремими SQLite та файловим сховищем: `dotnet test TaskTracker.sln`.

## Етап 4: фонові задачі, інтеграції та оптимізація

- Фоновий hosted service перевіряє прострочені задачі через налаштований інтервал.
- Знайдені прострочення зберігаються в списку внутрішніх оповіщень та надсилаються webhook-підписнику.
- Додано сторінку «Інтеграції» для перегляду статистики й перевірки зовнішнього webhook-endpoint.
- Додано кешований endpoint `/api/dashboard` зі статистикою проєктів, користувачів і задач.
- Списки задач підтримують параметри `skip` і `take` для пагінації й обмеження навантаження.
- Налаштування розміщені в розділі `Integrations` файлу `TaskTracker.Api/appsettings.json`.

## Етапи 5–6: JWT-автентифікація, авторизація та захист

- Форма «Зареєструватися» створює звичайний обліковий запис `Member`; роль не можна вибрати під час реєстрації. `POST /api/auth/bootstrap-admin` призначений для налаштованого початкового адміністратора, а `POST /api/auth/login` перевіряє пароль і повертає JWT. Паролі мають 12–128 символів і зберігаються як хеші ASP.NET Core Identity PasswordHasher.
- Початковий адміністратор налаштовується через User Secrets або змінні середовища. Пароль вводиться приховано й не зберігається в репозиторії. Існуючий акаунт без пароля безпечно завершується під час запуску, а хешований пароль не змінюється.
- Усі `/api` маршрути, крім `GET /api/health` та трьох auth-маршрутів, вимагають `Authorization: Bearer <token>`. Термін токена налаштовується `Jwt:LifetimeMinutes` (1–1440 хвилин).
- Керування обліковими записами та ролями, а також видалення задач дозволені лише `Admin`; створення/редагування/видалення проєктів і керування їхніми учасниками — `Admin` або `ProjectManager`. Роль звіряється з базою даних під час авторизації, тож старий JWT не зберігає адмін-доступ після зміни ролі.
- Signing key (мінімум 32 UTF-8 bytes) і bootstrap admin credentials задаються через User Secrets локально або секрети середовища розгортання.
- Login і реєстрація обмежені п’ятьма запитами на хвилину з однієї IP-адреси. Захисні заголовки включають CSP, `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy` і HSTS поза Development; auth-відповіді не кешуються.
- Вебінтерфейс має екран входу, тримає access token у `sessionStorage`, додає Bearer header до API-запитів і завершує сесію після 401.
