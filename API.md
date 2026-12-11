# API та вебінтерфейс

## Запуск

Перед першим запуском збережіть JWT signing key і bootstrap-адміністратора в User Secrets за інструкціями в розділі «Етапи 5–6» нижче.

```powershell
dotnet run --project TaskTracker.Api
```

Відкрийте `http://localhost:5279/` для інтерактивної панелі Task Tracker. Вона завантажує поточні дані з локального API й дає змогу створювати користувачів і проєкти, керувати учасниками, додавати задачі, змінювати їхні статуси, коментувати та завантажувати/скачувати файли. Кнопка оновлення перечитує стан із бази даних.

Перевірка стану API: `GET /api/health`.

Swagger UI у середовищі Development: `http://localhost:5279/swagger`. OpenAPI JSON: `http://localhost:5279/swagger/v1/swagger.json`.

## Файли

`POST /api/tasks/{taskItemId}/attachments?uploadedByUserId={guid}` приймає `multipart/form-data` з полем `file`. Це маршрут саме для завантаження фізичного файла. Завантажувач має бути власником або учасником проєкту задачі. Дозволені лише `.png`, `.jpg`, `.jpeg` із MIME-типами `image/png` або `image/jpeg` відповідно та коректною сигнатурою PNG/JPEG. Максимальний розмір задається `FileStorage:MaxFileSizeBytes` (типово 10 MiB); файли зберігаються у `FileStorage:RootPath` (типово `TaskTracker.Api/uploads`), а в SQLite записуються метадані та випадковий ключ сховища. Оригінальне ім'я файлу не використовується як шлях.

`GET /api/attachments/{id}/file` завантажує вміст, `DELETE /api/attachments/{id}` видаляє метадані та локальний вміст. Видалення задачі або проєкту також прибирає вміст локальних вкладень каскадно. `POST/PUT/DELETE /api/attachments` — окремий CRUD для метаданих; ці JSON-маршрути не копіюють файли у файлове сховище.

## Перевірки

```powershell
dotnet test TaskTracker.sln
```

Інтеграційні тести запускають API в тестовому хості, використовують окрему тимчасову SQLite-базу та тимчасове файлове сховище, перевіряють панель, валідацію й повний цикл завантаження/читання/видалення файлів. Тестові дані не записуються у звичайну базу застосунку.

Список задач підтримує фільтри `projectId`, `status`, пагінацію `skip`/`take` та сортування `sortBy`/`sortOrder`. Дозволені поля сортування: `createdAtUtc`, `updatedAtUtc`, `dueAtUtc`, `title`, `status`, `priority`; напрямок — `asc` або `desc`. Наприклад: `/api/tasks?status=Todo&skip=0&take=20&sortBy=title&sortOrder=asc`. Непідтримуване поле чи напрямок сортування повертає `400`.

EF Core міграції зберігаються в `TaskTracker.Api/Data/Migrations` і застосовуються автоматично під час запуску. Команди: `dotnet tool restore`, `dotnet ef migrations list --project TaskTracker.Api`, `dotnet ef database update --project TaskTracker.Api`.

Докладний перелік CRUD-маршрутів і правил зв'язків наведено в розділі CRUD API у `README.md`.

## Етап 4

- `GET /api/dashboard` — кешована статистика користувачів, проєктів і задач на 30 секунд.
- `GET /api/notifications` — останні внутрішні оповіщення фонових задач.
- `POST /api/integrations/webhook/test` — перевірка зовнішнього webhook; URL можна передати в полі `url` або налаштувати в `Integrations:WebhookUrl`.
- `GET /api/tasks?skip={число}&take={розмір сторінки}` — сторінкове читання задач із максимальним розміром сторінки 500.
- Фонове сканування прострочених задач налаштовується параметрами `Integrations:EnableOverdueScan` і `Integrations:OverdueScanIntervalSeconds`.

## Етап 5: автентифікація та доступ

Перед запуском задайте секрети поза репозиторієм:

```powershell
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
```

Задайте власний пароль завдовжки 12–128 символів у прихованому запиті. User Secrets зберігаються локально поза репозиторієм; на сервері використовуйте секрети платформи або змінні середовища. Signing key має щонайменше 32 UTF-8 bytes. Якщо bootstrap-акаунт із цим email вже є в базі, але не має хешу пароля, застосунок встановить йому роль Admin і пароль із секрету. Існуючий хешований пароль не перезаписується; змінювати email не потрібно.

- `POST /api/auth/register` — анонімна реєстрація: `{"displayName":"Ім'я","email":"user@example.com","password":"пароль-не-менше-12"}`. Роль завжди `Member`; пароль має 12–128 символів.
- `POST /api/auth/bootstrap-admin` — початкове налаштування адміністратора: приймає `displayName`, `email` і `password`, які мають збігатися з `Authentication:BootstrapAdmin` у секретах сервера. Endpoint не дозволяє довільно вибрати роль, перевіряє наявний хеш і повертає JWT; якщо конфігураційні облікові дані не задані або не збігаються — повертає `401`. Звичайна форма «Зареєструватися» використовує `/api/auth/register` і створює лише `Member`.
- `POST /api/auth/login` — анонімний вхід: `{"email":"user@example.com","password":"пароль"}`. Успішна відповідь містить `accessToken`, `tokenType: "Bearer"`, строк дії та публічні дані користувача.
- Для захищених API-запитів додайте заголовок `Authorization: Bearer <accessToken>`. API перевіряє підпис, issuer, audience та термін дії токена. Відсутній/невалідний токен дає `401`, недостатня роль — `403`.
- `Admin` керує користувачами та їхніми ролями, видаляє задачі; `Admin` і `ProjectManager` створюють/редагують/видаляють проєкти й керують учасниками. Роль перевіряється за актуальним записом у базі, включно з уже виданими JWT. Не можна видалити свій акаунт або понизити/видалити останнього адміністратора. Публічна реєстрація не приймає роль.
- Login і обидва registration endpoints обмежені п’ятьма запитами на хвилину з однієї IP-адреси; перевищення повертає `429` і `Retry-After`. Захисні заголовки включають CSP, MIME sniffing/frame/referrer захисти й HSTS поза Development.
- `PUT /api/users/{id}` від адміністратора може встановити пароль на старий обліковий запис, якщо поле `password` передане (12–128 символів). Для створення користувача через `POST /api/users` поле `password` обов'язкове.
- Swagger UI має Bearer scheme: спершу виконайте login, скопіюйте `accessToken`, натисніть **Authorize** і вставте токен (зі словом `Bearer` або без нього). Login, обидва registration endpoints і `/api/health` є публічними; bootstrap-admin захищений перевіркою конфігураційних облікових даних.
