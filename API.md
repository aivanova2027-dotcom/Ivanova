# API та тестовий інтерфейс

## Запуск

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
