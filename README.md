# Tafaqqad (تفقّد) – Backend API

<p align="center">
  <a href="https://basharalshaer.github.io/GraduationProject/">
    <img alt="Live preview" src="https://img.shields.io/badge/%E2%96%B6%20Live%20Preview-open%20the%20website-0d6e75?style=for-the-badge" />
  </a>
</p>

Tafaqqad is a property-inspection platform. A person who wants to buy an apartment, villa, commercial unit or land books an inspection from a licensed engineering office. The office assigns one of its engineers, the engineer inspects the property and uploads photos and notes, and the client receives a report with everything that needs repair.

This repository is the **ASP.NET Core Web API**. The React frontend (Vite, Arabic, right-to-left) talks to it over JSON.

## Live demo

**[Open the live preview of the website](https://basharalshaer.github.io/GraduationProject/)** (GitHub Pages).

It is the real React frontend running with sample data inside the browser, so it needs no backend and nothing you do is saved.
Log in with any email and password to see the client side: offices, comparing, booking, approving a price, paying, the inspection
report with its AI explanation and repair costs, the ads, and «عقاراتي». Registration, the office / engineer / admin portals and file
uploads are only available when you run the full system (see below). The frontend code is in
[Mahmoud915847/tafaqqaq-app](https://github.com/Mahmoud915847/tafaqqaq-app).

---

## Contents

1. [Tech stack](#tech-stack)
2. [Run it on your machine](#run-it-on-your-machine)
3. [Configuration](#configuration)
4. [How the system works](#how-the-system-works)
5. [API reference](#api-reference)
6. [Errors, limits and security](#errors-limits-and-security)
7. [Tests](#tests)
8. [Project structure](#project-structure)
9. [Troubleshooting](#troubleshooting)
10. [Team](#team)

---

## Tech stack

| Part | Technology |
|---|---|
| Framework | .NET 10, ASP.NET Core Web API (controllers) |
| Database | SQL Server LocalDB, Entity Framework Core (code-first migrations) |
| Auth | JWT Bearer tokens, roles: `Client`, `Office`, `Engineer`, `Admin` |
| Passwords | `PasswordHasher<User>` (hashing only, not full Identity) |
| API docs | Swagger UI (Swashbuckle), with an **Authorize** button for the JWT |
| Email | `ConsoleEmailSender`: emails are printed to the log during development |
| Files | `LocalFileStorage`: uploads are saved in a private `Uploads/` folder |
| QR codes | QRCoder (MIT), for the code on the report PDF |
| PDF | QuestPDF with the Cairo font. It is used under the QuestPDF Community License for this educational project; check the license again before any commercial use |
| Tests | xUnit and `WebApplicationFactory`: integration tests on a real SQL Server database (see [Tests](#tests)) |
| Frontend | React 19 + Vite + react-router (separate project) |

---

## Run it on your machine

### 1. Install the tools (once)

- **Visual Studio 2026** with the **ASP.NET and web development** workload. This also installs the **.NET 10 SDK** and **SQL Server LocalDB**.
- **Git**.
- **Node.js LTS**, only if you also run the frontend. It includes `npm`.

### 2. Get the code

```bash
git clone <repo-url>
cd GraduationProject
git checkout master
```

Open the solution (`.sln` / `.slnx`) in Visual Studio.

### 3. Create your User Secrets

Secrets are **never** committed. Each developer creates their own.

In Visual Studio: right-click the **Tafaqqad.Api** project → **Manage User Secrets**, and paste:

```json
{
  "Jwt": {
    "Key": "put-a-random-string-of-at-least-32-characters-here"
  },
  "Seed": {
    "AdminEmail": "admin@tafaqqad.local",
    "AdminPassword": "ChooseAStrongPassword1"
  }
}
```

- `Jwt:Key` must be **at least 32 characters**, or the app refuses to start.
- `Seed:AdminEmail` / `Seed:AdminPassword` create the **first admin account** the first time the app runs.
- Never share your `secrets.json`. Make your own values.

Command-line alternative (run inside the project folder):

```bash
dotnet user-secrets set "Jwt:Key" "put-a-random-string-of-at-least-32-characters-here"
dotnet user-secrets set "Seed:AdminEmail" "admin@tafaqqad.local"
dotnet user-secrets set "Seed:AdminPassword" "ChooseAStrongPassword1"
```

### 4. Create the database

In Visual Studio: **Tools → NuGet Package Manager → Package Manager Console**, then:

```powershell
Update-Database
```

This creates `TafaqqadDb` in LocalDB with all tables. When the app first starts, the seeder adds the admin account and the 9 report section types (5 for buildings, 4 for land).

Command-line alternative: `dotnet ef database update` (needs `dotnet tool install --global dotnet-ef`).

**After every `git pull` that brings a new file in `Migrations/`, run `Update-Database` again.** Without it the API fails with errors such as `Invalid column name` (for example, the reviews change adds `ReviewerName` to `Reviews`).

### 5. Run the API

Press **Ctrl+F5** (or **F5** to debug) with the **https** profile.

- Swagger opens at **https://localhost:7281/swagger**.
- If the browser warns about the certificate, run once: `dotnet dev-certs https --trust`.
- To call protected endpoints in Swagger: `POST /api/auth/login`, copy the `token`, click **Authorize**, and paste it.

### 6. Run the frontend (optional)

In the frontend folder:

```bash
npm install
```

Create a `.env` file next to `package.json`:

```
VITE_API_URL=https://localhost:7281/api
```

Then:

```bash
npm run dev
```

Open **http://localhost:5173**. The port must be listed in `Cors:Origins` (see [Configuration](#configuration)). If Vite picks another port such as 5176, close other running dev servers and start again.

### 7. Where to find emails, codes and links

Email is not really sent during development. OTP codes, set-password links and reset links are **printed to the log**:

- **F5:** the Visual Studio **Output** window (show output from: *Tafaqqad.Api*).
- **Ctrl+F5:** the console window that opens with the app.

### 8. Start everything with one click (demo)

| File | What it does |
|---|---|
| `start-demo.cmd` | Updates the database, starts the API and the website, and opens the browser. Booking expiry is off |
| `backup-demo.cmd` | Saves your database and uploaded files into `demo-data/tafaqqad-demo.zip` |
| `restore-demo.cmd` | Replaces your database with that zip. It first keeps a copy of your data in `demo-data` |

To give the whole team the same data: one person runs `backup-demo.cmd` and shares the zip (USB or Drive, **never Git**: it holds accounts). The others put it in their own `demo-data` folder and run `restore-demo.cmd`.

It works **without internet** once `start-demo.cmd` has run one time on that machine. Only these need internet: the map background, the Google font, and a new AI explanation of a report.

---

## Configuration

### `appsettings.json` (committed, no secrets)

| Key | Example | Meaning |
|---|---|---|
| `ConnectionStrings:Default` | `Server=(localdb)\MSSQLLocalDB;Database=TafaqqadDb;...` | Database connection (Windows login, no password) |
| `Jwt:Issuer` | `Tafaqqad.Api` | Token issuer |
| `Jwt:Audience` | `Tafaqqad.Client` | Token audience |
| `Jwt:ExpiresMinutes` | `120` | Login token lifetime |
| `BookingExpiry:Enabled` | `true` | Closes unpaid bookings that nobody answered (`BookingExpiryWorker`). Off in the tests |
| `BookingExpiry:ReplyHours` | `48` | How long the office or the client has to reply |
| `BookingExpiry:CheckEveryMinutes` | `60` | How often it checks |
| `Commission:Percent` | `10` | The platform's share of a paid booking (0–100), taken from the office's money. Copied onto each payment, so a change only affects new payments |
| `App:FrontendBaseUrl` | `http://localhost:5173` | Used to build the links in emails (`/set-password?token=...`) and the link inside the QR of a report (`/verify/{token}`). It is printed on the PDF, so set the real address **before** issuing a report: a phone can't open `localhost` |
| `Cors:Origins` | `["http://localhost:5173", ...]` | Frontend addresses allowed to call the API |

### User Secrets (per developer, never committed)

| Key | Rule |
|---|---|
| `Jwt:Key` | At least 32 characters |
| `Seed:AdminEmail` | First admin's email |
| `Seed:AdminPassword` | First admin's password. Use a strong, unique value, and change it before the API runs anywhere other than your own machine |

### Startup checks

The app **refuses to start** with a clear message if `Jwt:Key` is missing or too short, or if `Jwt:Issuer`, `Jwt:Audience`, `ConnectionStrings:Default`, `App:FrontendBaseUrl` or `Cors:Origins` is missing.

> User Secrets load **only in the Development environment**. On a real server, set the same keys as environment variables, using a double underscore: `Jwt__Key`, `Seed__AdminEmail`, and so on.

---

## How the system works

### Accounts

| Role | How the account is created |
|---|---|
| **Client** | Registers alone, then verifies the email with a **6-digit code** (OTP, 10 minutes, 5 tries, 60-second resend cooldown) |
| **Office** | Fills a **public request form** with license and commercial-register files and gets a reference number like `REQ-2026-0001`. The **admin** approves it, rejects it with a reason, or asks for more information. On approval the office receives a **set-password link** (48 hours) |
| **Engineer** | Created by **their office**, and receives a set-password link (48 hours) |
| **Admin** | The first admin comes from the seeder (User Secrets) |

**Login order:** a wrong or missing password returns **401**, then a suspended account returns **403**, then an account that isn't activated returns **403** with `code: "EMAIL_NOT_VERIFIED"` (client) or `code: "NOT_ACTIVATED"` (office or engineer).

### Office status

| Status | Visible to clients? | Meaning |
|---|---|---|
| `Incomplete` | No | Just approved, or missing something |
| `Active` | **Yes** | Has at least 1 active engineer, at least 1 price, a daily capacity above 0, and at least 1 open working day |
| `Suspended` | No | Suspended by the admin, only when the office has no paid work; its unpaid bookings are cancelled (see [Booking rules](#booking-rules)). The office can log in and view its data, but every change returns 403 |

The status switches between `Incomplete` and `Active` **automatically** after every change to prices, schedule or engineers (`OfficeStatusService`). Only the admin moves an office into or out of `Suspended`. Reactivating runs the same rule, so the office goes back to Active only if it is complete.

### Audit log

Every important change writes an `AuditLog` row in the **same database save** as the change: request approved or rejected, prices, capacity, engineers added or deactivated, the office going live, suspensions. The admin can search it, and it can't be edited or deleted. Hiding a review comment writes a `ReviewCommentHidden` row that keeps the hidden text in `OldValue`.

### Bookings

A client can already **create** a booking request (see [Client bookings](#client-bookings--apiclientbookings-client)). It starts as `Requested`, saves a snapshot of the chosen price, writes the first status-history row and emails the office.

### Booking rules

These rules hold on every endpoint that touches bookings, so the client pages, the office pages and the dashboard always agree.

**Paid and unpaid.** `Paid` and `InProgress` are **paid work**: the client has paid and an engineer is assigned. `Requested`, `Accepted`, `PriceProposed` and `PriceApproved` are **unpaid**.

**Expired bookings.** An unpaid booking whose day has passed (Jordan calendar) is *expired*. Nothing can happen to it any more, so it is worked out from the date: there is no status change and no background job.

- It appears in the **closed** tab, with `isExpired: true` in the list and in the details.
- The client gets `canCancel`, `canApprovePrice` and `canPay` all `false`; the office gets `needsDecision: false`.
- It does **not** count towards the client's limit of 5 open requests, and not in the office dashboard's `newRequests`.
- The tab badge counts follow the same rule.

**Office dashboard counts** (`GET /api/office/dashboard` → `bookings`) use the same groups as the tabs of `GET /api/office/orders`:

| Field | What it counts |
|---|---|
| `newRequests` | `Requested` + `Accepted`, expired ones excluded |
| `inProgress` | `Paid` + `InProgress` |
| `completedThisMonth` | `Completed` bookings whose report was issued since the start of the current Jordan month |

**Suspending an office** (`POST /api/admin/offices/{id}/suspend`):

1. If the office has any **paid work**, the request is refused with **409** `OFFICE_HAS_ACTIVE_WORK` (`count`, `nextDate`). The admin waits until those inspections are completed.
2. Otherwise the office is suspended and **all its unpaid bookings are cancelled** (history note "The office was suspended by the platform."). The office, the bookings and the audit row are saved together in **one** save. If a client pays one of those bookings at the same moment, the save fails with 409 and nothing changes.
3. After saving, the owner is emailed, and so is every client whose booking date is today or later. Expired bookings are cancelled quietly. A failed email never fails the request.

**Deactivating an engineer** (`POST /api/office/engineers/{id}/deactivate`) is refused with **409** `ENGINEER_HAS_BOOKINGS` (`count`, `nextDate`) while the engineer has an open inspection (`PriceProposed`, `PriceApproved`, `Paid` or `InProgress`). A deactivated engineer can't log in, and there is no reassign yet, so those inspections must be completed or cancelled first.

**Payment methods** (`POST /api/client/bookings/{id}/pay`): only `card` (the default when none is sent) and `cliq`. The fake gateway's `test-decline` is accepted **only in Development**. Anything else returns **400** `INVALID_PAYMENT_METHOD`.

**Report checklist.** Each report section has a fixed list of items (`SectionItemTypes`, seeded by section name) and the engineer's answers go in `ReportItems`: `Ok`, `NeedsMaintenance`, `Bad` or `NotApplicable` (غير موجود), plus notes, extra problems with their own name, and photos (`ReportPhotos.ReportItemId`). `GET /api/engineer/inspections/{bookingId}/report` returns `items` next to each section: a draft lists the whole checklist, an issued report only what was saved. The client's and the office's report views, the PDF and the AI explanation include the saved items. 

| Call (under `…/report`) | What it does |
|---|---|
| `PUT sections/{sectionTypeId}/items` | Saves one item: `itemTypeId` (checklist) or `itemId` (extra problem); neither + `name` adds a new one. `rating` and `notes` replace what was saved. Returns the whole report. |
| `DELETE items/{itemId}` | Deletes an extra problem and its photos (a checklist item can't be deleted). |
| `POST sections/{sectionTypeId}/photos` with `ItemId` | A photo of one item (3 per item; the section itself keeps its 6). |

A section with items takes its rating from them: the worst one wins, `NotApplicable` only when **every** item is, otherwise it isn't rated yet. Setting such a section's rating with `PUT …/report` returns `SECTION_HAS_ITEMS` (its notes can still be sent, without `rating`). A `NotApplicable` section is left out of the score. Up to 10 extra problems per section. A report with no items at all works with the section ratings, as before.

**Report completeness.** One rule decides when a report can be issued, and the live report (`missing` list) shows the same thing the issue endpoint checks:

| `missing` item | Meaning |
|---|---|
| A section's Arabic name | That section isn't rated yet |
| `NOTES:` + the section's Arabic name | The section is `NeedsMaintenance` or `Bad` but has no note (a problem must be explained) |
| `SUMMARY` | No summary written |
| `ITEM:` section/item | Checklist reports: the item isn't rated |
| `ITEM_NOTES:` section/item | Checklist reports: a `NeedsMaintenance` or `Bad` item has no note |
| `NOTHING_APPLICABLE` | Checklist reports: every item is `NotApplicable` |

`POST /api/engineer/inspections/{bookingId}/report/issue` returns **409** `REPORT_INCOMPLETE` with the `missing` list while anything is left.

### Reviews

A client can review a booking **once**, after it is `Completed`.

- Only the client who owns the booking can review it. Someone else's booking gives 404.
- The rating is a whole number from 1 to 5. The comment is optional, up to 1000 characters.
- `nameDisplay` chooses how the reviewer appears: `FirstName`, `FullName` or `Anonymous`. The name is saved with the review, so changing a profile later doesn't change old reviews. An anonymous review has `reviewerName: null`.
- The public list and the office list never return the booking id, the client id or the client's email, so an anonymous client can't be identified.
- The office's `ratingAvg` and `ratingCount` are stored and recomputed on every new review. A database lock per office stops two reviews that arrive together from losing an update, and a unique index on the booking stops a double review.
- A review can't be edited or deleted. If a comment is abusive, the office contacts the admin, who can **hide the comment**. The text is removed, the **stars stay** (so the average doesn't change), the old text is kept in the audit log, and both the client and the office are emailed. The office email doesn't name the client.
- `GET /api/client/bookings/{id}` returns `canReview` (true for a completed booking without a review) and, after reviewing, the `review`.

### Issued reports: PDF, QR and verification

- When a report is issued, its PDF is created: the office seal, the engineer and their syndicate number, the score, the sections, and a QR code. If the file is missing later, it is built again on the next download.
- The QR holds a random 128-bit code (`InspectionReport.VerifyToken`), made when the report is issued. It is not the report number, because `RPT-2026-0002` is easy to guess.
- Anyone who scans it sees the original report number, score, date, office, engineer and property type, and compares them with the paper. The answer never holds the client, the address or any id. `officeCity` is the city of the office, not of the property.
- A wrong code and a report that isn't issued get the same **404** `REPORT_NOT_FOUND`.
- Limit: the check reveals a changed number, score or date, but not a changed sentence inside the report.
- Reports issued before this feature have no QR.

### Land reports

Land has four sections of its own (weights in brackets): التربة وسطح الأرض (30), الميول والمياه (25), الحدود والعوائق (20) and الوصول والخدمات (25). Every other property type keeps the five building sections.

- `ReportSectionTypes` is the only place that decides which sections a report has. A land report already written with the building sections keeps them.
- The report has `isLand: true`. The client and office view and the PDF also carry a `notice`: this is a visual inspection, and it doesn't replace a soil investigation report.
- The sections and weights are the team's proposal and need the review of a civil engineer.

### Repair cost

The engineer can write a rough cost (from, to, in whole dinars) for a section that is `NeedsMaintenance` or `Bad`. It is optional.

- **The AI never estimates a cost and never receives these numbers.** They come only from the engineer.
- The cost doesn't change the score. It is removed when the section has no problem any more, and can't change after the report is issued.
- The client and office view returns `repairCost: { min, max, isPartial, notice }`, or null when no cost was given. `isPartial` means that a section with a problem has no cost. The `notice` (a rough estimate, not a quote) is always shown beside the total.

### Featured offices

The admin features an **Active** office until a date. The deal is made outside the platform and no money is stored. Featured offices show in their own block, in random order, and **never change the "top rated" list**, which asks for offices with at least 3 reviews (`minReviews=3`). An office that stops being Active disappears from the block, but its period keeps running.

### Ads of maintenance companies

1. A company sends the public form (no account).
2. The admin rejects the request, or approves it with the report sections and the last day.
3. The ad shows to the client under a section of their report that needs work, at most three ads per section, picked at random.

- Ads are not in the PDF, don't reach the AI, and never change the score. Land sections can't have ads.
- Payment happens outside the platform.
- A click is stored with the ad and the time only, nothing about the visitor, so the numbers are estimates.
- Changing the last day of an ended or stopped ad puts it back on air.

---

## API reference

Base URL: `https://localhost:7281/api`. JSON uses camelCase. Enum values are sent and returned as **strings** (for example `"Apartment"`).

**Property types:** `Apartment`, `Villa`, `Commercial`, `Land`.

### Auth – `api/auth`

| Method | Route | Who | Purpose |
|---|---|---|---|
| POST | `/register` | public | Client sign-up; emails an OTP |
| POST | `/verify-otp` | public | `{ email, code }` activates and logs in the client |
| POST | `/resend-otp` | public | Sends a new code (always 200) |
| POST | `/login` | public | `{ email, password }` returns `{ token, user }`. 5 wrong passwords in a row lock the email for 15 minutes (429 `ACCOUNT_LOCKED`, `retryAfterSeconds`); resetting the password opens it |
| GET | `/me` | logged in | The current user |
| POST | `/set-password` | public (token) | Office or engineer activation |
| POST | `/forgot-password` | public | Emails a 1-hour reset link (always 200) |
| POST | `/reset-password` | public (token) | Sets a new password |

### Office account requests – `api/office-requests` (public)

| Method | Route | Purpose |
|---|---|---|
| POST | `/` | Submit the request (**multipart**: fields and `LicenseFile`, `CommercialRegFile`, optional `LogoFile`; JPG, PNG or PDF, max 5 MB, checked by magic bytes). Returns `{ referenceNo }` |
| POST | `/track` | `{ referenceNo, email }` returns the status and the admin's message |
| POST | `/respond` | Answer an info request with a new description or files |

### Admin – request review – `api/admin/office-requests` (Admin)

| Method | Route | Purpose |
|---|---|---|
| GET | `/?status=&search=&page=&pageSize=` | Request queue with counts per status |
| GET | `/{id}` | Details, documents, automatic duplicate checks |
| GET | `/{id}/documents/{docId}` | Download a document |
| POST | `/{id}/approve` | Creates the office user, the office and the set-password link |
| POST | `/{id}/resend-activation` | A new 48-hour link |
| POST | `/{id}/reject` | `{ reason }` |
| POST | `/{id}/request-info` | `{ message }` |

### Admin – offices – `api/admin/offices` (Admin)

| Method | Route | Purpose |
|---|---|---|
| GET | `/?status=&search=&page=&pageSize=` | All offices (any status) with `statusCounts` |
| GET | `/{id}` | Owner, completeness checklist, engineers, last 20 audit rows |
| POST | `/{id}/suspend` | `{ reason }` (5–500 characters). Refused with 409 `OFFICE_HAS_ACTIVE_WORK` while the office has paid work; otherwise hides the office, cancels its unpaid bookings and emails the owner and the affected clients. Returns `{ status, emailSent, cancelledBookings, clientEmailsSent }` |
| POST | `/{id}/reactivate` | Lifts the suspension; Active again only if complete |
| POST | `/{id}/feature` | `{ "until": "2027-01-31" }`: the last featured day (Jordan calendar, at most 366 days ahead). Calling it again changes the date. 409 `OFFICE_NOT_ACTIVE`, 400 `INVALID_UNTIL` |
| POST | `/{id}/unfeature` | Ends it now. 409 `NOT_FEATURED` |

The list also takes `featured=true`, and returns `featuredCount`.

### Admin – audit log – `api/admin/audit-logs` (Admin)

| Method | Route | Purpose |
|---|---|---|
| GET | `/?officeId=&action=&actor=&search=&from=&to=&page=&pageSize=` | Search all audit rows, newest first (`to` includes the whole day) |
| GET | `/actions` | The action names, for a dropdown |

### Admin – commission – `api/admin/commission` (Admin)

| Method | Route | Purpose |
|---|---|---|
| GET | `/?from=&to=` | The platform's commission: `earned` (report issued, or a late cancel that kept part of the price), `pending` (paid, no report yet) and `offices`. `from` and `to` are Jordan days, both included, and filter the earned part only |

### Admin – ad requests – `api/admin/ad-requests` (Admin)

| Method | Route | Purpose |
|---|---|---|
| GET | `/?status=&search=&page=&pageSize=` | Requests with counts per status (`Pending`, `Approved`, `Rejected`) |
| GET | `/{id}` | Details; `canReview` is true while it is pending |
| GET | `/{id}/image` | The ad image |
| POST | `/{id}/approve` | `{ sectionTypeIds, until }`. The ad starts now and runs through `until` (at most 366 days ahead). 400 `SECTIONS_REQUIRED`, `INVALID_SECTIONS`, `INVALID_UNTIL`; 409 `NOT_PENDING`, `APPROVE_FAILED` |
| POST | `/{id}/reject` | `{ reason }`. 409 `NOT_PENDING` |

### Admin – ads – `api/admin/ads` (Admin)

| Method | Route | Purpose |
|---|---|---|
| GET | `/section-types` | The report sections an ad can show under |
| GET | `/?state=&search=&page=&pageSize=` | Ads with counts per state (`Active`, `Expired`, `Deactivated`), `clicks` and `clicksLast30Days` |
| POST | `/{id}/duration` | `{ until }`: a new last day. 400 `INVALID_UNTIL` |
| POST | `/{id}/deactivate` | Stops a running ad. 409 `NOT_ACTIVE` |

### Office portal – `api/office/...` (Office)

The office is always taken from the logged-in user's token, never from the request.

| Method | Route | Purpose |
|---|---|---|
| GET / PUT | `/profile` | Name, city, phone, description, plus the completeness checklist |
| GET / PUT | `/prices` | The price per square metre for each property type: `{ items: [{ propertyType, pricePerM2 }] }` (PUT replaces the list). One price per type, 0.05–1000 JOD, rounded to 2 decimals |
| GET / PUT | `/schedule` | Daily capacity (1–50) and all 7 working days |
| GET / POST | `/engineers` | List engineers / create one (emails a set-password link) |
| PUT | `/engineers/{id}` | Edit an engineer |
| POST | `/engineers/{id}/deactivate` | Deactivate an engineer (they can't log in). Refused with 409 `ENGINEER_HAS_BOOKINGS` while they have an open inspection |
| POST | `/engineers/{id}/reactivate` | Reactivate an engineer |
| POST | `/engineers/{id}/resend-activation` | A new set-password link |
| GET | `/dashboard` | Status, live or not, checklist, counts, and booking counts (`newRequests`, `inProgress`, `completedThisMonth`) |
| GET | `/activity` | The office's last 20 audit rows |

### Public offices – `api/offices` (no login)

Only **Active** offices are returned. An Incomplete, Suspended or unknown office gives **404**.

| Method | Route | Purpose |
|---|---|---|
| GET | `/?city=&propertyType=&maxPricePerM2=&minRating=&minReviews=&search=&sort=rating\|price\|newest&page=&pageSize=` | Office list with `total` and `cities`. `minReviews` keeps only offices with that many reviews |
| GET | `/featured?count=` | Active offices that are featured now, in random order (`count` 1–8, default 4) |
| GET | `/{id}` | Details: description, `prices` (`pricePerM2` per property type), `startingPricePerM2`, working hours (week starts Saturday), engineer count |
| GET | `/{id}/logo` | The logo image (PNG or JPG only) |
| GET | `/compare?ids=id1,id2,...` | Compare 2–4 offices side by side; unavailable ones are listed in `missingIds` |

### Public ads – `api/ad-requests` and `api/ads` (no login)

| Method | Route | Purpose |
|---|---|---|
| POST | `/api/ad-requests` | Apply for an ad (**multipart**): `CompanyName`, `ContactName`, `Email`, `Phone` or `WebsiteUrl` (`https` only), `Description` (up to 300), `Image` (JPG or PNG, max 5 MB). Returns `{ referenceNo, message }`. 400 `CONTACT_REQUIRED`, `INVALID_PHONE`, `INVALID_WEBSITE`, `INVALID_IMAGE`; 409 `REQUEST_ALREADY_OPEN` |
| GET | `/api/ads?sectionTypeIds=a&sectionTypeIds=b` | Running ads for these sections (at most 5 asked), as a flat list with a `sectionTypeId` on each. Ask only for sections that need work |
| GET | `/api/ads/{id}/image` | The image of a running ad |
| POST | `/api/ads/{id}/click` | Counts a click (204) |

### Reports – view, PDF and verification

| Method | Route | Who | Purpose |
|---|---|---|---|
| GET | `/api/client/bookings/{bookingId}/report` | Client | The issued report of the client's own booking. 404 `REPORT_NOT_READY` before that |
| GET | `/api/office/orders/{bookingId}/report` | Office | The report of the office's own order, draft or issued |
| GET | `/api/reports/{reportId}/pdf` | Admin, or the report's engineer, office or client | Downloads the PDF of an issued report. Anyone else gets 404 |
| GET | `/api/reports/verify/{token}` | public | The page behind the QR: `{ reportNo, officeName, officeCity, engineerName, issuedAt, overallScore, propertyType }`. 404 `REPORT_NOT_FOUND` |
| PUT | `/api/engineer/inspections/{bookingId}/report/sections/{sectionTypeId}/repair-cost` | Engineer | `{ min, max }`, or both null to remove it. Returns the whole report. 400 `INVALID_COST`, `UNKNOWN_SECTION`; 409 `SECTION_HAS_NO_PROBLEM`, `REPORT_ISSUED`, `NOT_IN_PROGRESS` |

### Client properties – `api/client/properties` (Client)

| Method | Route | Purpose |
|---|---|---|
| GET | `/?page=&pageSize=` | The client's own properties, the last booked first. Each has its `bookings` (newest first) with the issued `report` or null. `pageSize` is 1–50 |

Bookings made before this feature each created their own property, so an old property can appear more than once.

### Client bookings – `api/client/bookings` (Client)

| Method | Route | Purpose |
|---|---|---|
| POST | `/` | Create a booking request for an **Active** office |

Body:

```json
{
  "officeId": "…",
  "propertyType": "Apartment",
  "scheduledDate": "2026-11-30",
  "timeSlot": "Morning",
  "property": {
    "areaM2": 120, "floor": 2, "bedrooms": 3, "bathrooms": 2, "buildingAge": 5,
    "hasElevator": true, "hasParking": false,
    "address": "…", "lat": 31.953812, "lng": 35.910635,
    "locationUrl": "https://maps.app.goo.gl/…"
  }
}
```

- **To book again for a saved property**, send `propertyId` (from `GET /api/client/properties`) instead of `propertyType` and `property`; sending both, or neither, gives **400**. The saved details are used as they are, and the price is calculated again. A property that isn't the client's gives **404** `PROPERTY_NOT_FOUND`.
- `propertyType` is `Apartment`, `Villa`, `Commercial` or `Land`; the office must have a price per m² for it (`prices` in `GET /api/offices/{id}`). The starting price is calculated by the server: **price per m² × `areaM2`, rounded to 2 decimals**, and saved in the booking (later price changes don't affect it). The client never sends a price.
- `areaM2` is 10–100000; `floor` -5–100; `bedrooms` and `bathrooms` 0–50; `buildingAge` 0–200 (these four are optional); `address` is 5–300 characters.
- Send both `lat` and `lng` (the pin on the map), or neither. **A booking needs a location: the pin, `locationUrl`, or both** (neither gives **400** `LOCATION_REQUIRED`). `locationUrl` is an `http(s)` link of at most 500 characters to Google Maps (`google.com/maps`, `maps.google.com`, `maps.app.goo.gl`, `goo.gl/maps`), Waze, Apple Maps or OpenStreetMap, otherwise **400** `INVALID_LOCATION_URL`. The server only stores the link and never opens it. The client booking details, the office order details and the engineer inspections return `lat`, `lng` and `locationUrl`.
- The date is from **tomorrow** (Jordan time) up to **60 days** ahead, on a day the office is open.
- A client can have at most **5 open (unpaid) requests**, and only one per office per day.
- An office takes at most its daily capacity per day. A database lock per office and day stops two clients from taking the last place.

**201** returns `{ id, status, scheduledDate, timeSlot, initialPrice, pricePerM2, areaM2, officeName, propertyType, emailSent, message }`. An office that isn't Active gives **404**.

| Status | `code` | Meaning |
|---|---|---|
| 400 | `PRICE_NOT_FOUND` | The property type is unknown or this office has no price for it (any more) |
| 400 | `LOCATION_INCOMPLETE` | Only one of `lat` / `lng` was sent |
| 400 | `LOCATION_REQUIRED` | Neither a pin (`lat` + `lng`) nor `locationUrl` was sent |
| 400 | `INVALID_LOCATION_URL` | `locationUrl` is not a link to an allowed map site |
| 400 | `DATE_TOO_SOON` | Today or earlier |
| 400 | `DATE_TOO_FAR` | More than 60 days ahead |
| 400 | `OFFICE_CLOSED` | The office is closed on that weekday |
| 400 | `INVALID_TIME_SLOT` | `timeSlot` is not `Morning` (9-13) or `Afternoon` (13-17). It is optional: null means any time |
| 400 | `SLOT_CLOSED` | The office is closed in that part of the day |
| 403 | `ACCOUNT_NOT_ACTIVE` | The client account isn't active |
| 404 | `PROPERTY_NOT_FOUND` | `propertyId` is unknown or belongs to another client |
| 409 | `TOO_MANY_OPEN_BOOKINGS` | Already 5 open requests |
| 409 | `DUPLICATE_BOOKING` | Already an open request with this office on that day |
| 409 | `FULLY_BOOKED` | The office has no place left that day |
| 409 | `SLOT_BUSY` | Too many people are booking that day; try again |

### Reviews

| Method | Route | Who | Purpose |
|---|---|---|---|
| POST | `/api/client/bookings/{bookingId}/review` | Client | Review a completed booking (see the body below) |
| GET | `/api/offices/{officeId}/reviews?page=&pageSize=` | public | Reviews of an **Active** office, newest first. `pageSize` is 1–50 (default 10). An office that isn't Active gives 404 |
| GET | `/api/office/reviews` | Office | The office's own reviews, same shape as the public list |
| GET | `/api/admin/reviews?officeId=&hasComment=&page=&pageSize=` | Admin | All reviews, with the client's email and the office name. `pageSize` is 1–100 (default 20) |
| POST | `/api/admin/reviews/{id}/hide-comment` | Admin | `{ "reason": "..." }` (5–500 characters). Hides the comment and keeps the stars. Returns `{ id, officeId, rating, commentHidden, clientEmailSent, officeEmailSent, message }` |

Body of the client review:

```json
{ "rating": 5, "comment": "Professional and on time.", "nameDisplay": "FirstName" }
```

`comment` and `nameDisplay` are optional. **201** returns the saved review. The public and office lists return `{ total, page, pageSize, items, ratingAvg, ratingCount }`, where each item is `{ id, rating, comment, reviewerName, createdAt }`. `comment` and `reviewerName` can be `null` (no comment, anonymous, or a hidden comment).

| Status | `code` | Meaning |
|---|---|---|
| 400 | `INVALID_NAME_DISPLAY` | `nameDisplay` is not `FirstName`, `FullName` or `Anonymous` |
| 404 | none | The booking isn't the client's, or doesn't exist |
| 409 | `NOT_COMPLETED` | The booking isn't completed yet |
| 409 | `ALREADY_REVIEWED` | The booking already has a review |
| 409 | `REVIEW_BUSY` | Too many reviews for this office at the same moment; try again |
| 409 | `NO_COMMENT` | Hide comment: there is no comment to hide (already hidden, or never written) |

---

## Errors, limits and security

### Error format

Every error has a JSON body the frontend can read:

```json
{ "message": "Human-readable reason", "traceId": "00-..." }
```

- Some errors add a `code` (for example `EMAIL_NOT_VERIFIED`, `NOT_ACTIVATED`).
- Validation errors use the standard ASP.NET `errors` object.
- Codes for the [booking rules](#booking-rules):

| Status | `code` | Where | Meaning |
|---|---|---|---|
| 409 | `OFFICE_HAS_ACTIVE_WORK` | suspend office | The office has paid inspections (`count`, `nextDate`) |
| 409 | `ENGINEER_HAS_BOOKINGS` | deactivate engineer | The engineer has open inspections (`count`, `nextDate`) |
| 400 | `INVALID_PAYMENT_METHOD` | pay | Not `card` or `cliq` |
| 409 | `REPORT_INCOMPLETE` | issue report | Something is still in `missing` |
| 400 | `INVALID_NAME_DISPLAY` | review | Not `FirstName`, `FullName` or `Anonymous` |
| 409 | `NOT_COMPLETED` | review | The booking isn't completed yet |
| 409 | `ALREADY_REVIEWED` | review | The booking already has a review |
| 409 | `REVIEW_BUSY` | review | Too many reviews for this office at once; try again |
| 409 | `NO_COMMENT` | hide comment | The comment is already hidden or was never written |

- Unexpected errors return **500** with a generic message. Full details appear only in Development (`detail`), and every error is logged with its `traceId`.

| Status | Meaning |
|---|---|
| 400 | Invalid input |
| 401 | Not logged in, or a wrong email or password |
| 403 | Logged in but not allowed (wrong role, suspended, not activated) |
| 404 | Not found (or hidden, for offices that aren't Active) |
| 409 | Conflicts with existing data (duplicate, wrong state) |
| 413 | Request too large |
| 429 | Too many requests; see `retryAfterSeconds` and the `Retry-After` header |
| 500 | Server error |

### Rate limits (per IP address)

| Policy | Limit | Endpoints |
|---|---|---|
| `login` | 10 per 5 minutes | login, verify OTP, set password, reset password |
| `send-code` | 5 per 15 minutes | register, resend OTP, forgot password, resend engineer activation |
| `public-form` | 5 per hour | office request form, respond, track, ad request form |
| `ad-click` | 20 per minute | clicks on an ad |
| `create-booking` | 10 per hour, **per logged-in user** | create a booking |
| global | 300 per minute | everything |

Counters are kept in memory; restarting the API resets them.

### Security measures

- Passwords are hashed; email-link tokens are stored only as SHA-256 hashes and are single-use. OTP codes are stored as HMAC-SHA256.
- Uploads are checked by **magic bytes**, stored outside `wwwroot`, and served only through `ResolvePath`, which blocks path traversal.
- Offices only ever see their own data (the office id comes from the JWT).
- The public and office review lists never contain booking ids, client ids or client emails.
- Secrets live in User Secrets or environment variables, never in the repo.
- Security headers on every response: `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`, a strict CSP on JSON, and HSTS outside Development.
- Swagger is enabled in Development only.

---

## Tests

The integration tests start the real API in memory and call it over HTTP, on top of a **separate test database**. They need a real SQL Server because the code uses SQL Server features (application locks, `ExecuteUpdate`) that in-memory providers don't have.

| Part | Detail |
|---|---|
| Project | `Tafaqqad.Api.Tests` (xUnit 2.9.3 and `Microsoft.AspNetCore.Mvc.Testing`) |
| Database | `TafaqqadDb_Tests`. It is **dropped and rebuilt with all migrations on every run** and never touches `TafaqqadDb` |
| Settings | Set by the test factory (a test-only `Jwt:Key` and a test admin account). No User Secrets are needed |
| Emails | Replaced by an in-memory sender, so a test can check who received an email |

Run all the tests (the API does not need to be running):

```powershell
dotnet test .\Tafaqqad.Api.Tests
```

By default the tests connect to `Server=localhost;Database=TafaqqadDb_Tests;Trusted_Connection=True;TrustServerCertificate=True`, which is a full SQL Server on your machine. The setup above uses **LocalDB**, so on a machine with only LocalDB set the connection string first (in the same PowerShell window):

```powershell
$env:TAFAQQAD_TEST_CONNECTION = "Server=(localdb)\MSSQLLocalDB;Database=TafaqqadDb_Tests;Trusted_Connection=True;TrustServerCertificate=True"
```

**Safety rule:** the database name must end with `_Tests`. Otherwise the tests refuse to start, because they delete and recreate that database.

What is covered: the public offices list and the admin login, the client review endpoint (rules, errors, name display, the office average), the admin moderation (hide a comment, the audit row, both emails, roles), the public, office and admin review lists, and requests that arrive at the same moment (two reviews of one booking, eight clients reviewing one office). Also: featured offices, ad requests and ads, the QR verification (with the exact list of public fields), client properties and booking a saved property, land reports, and repair costs. GitHub Actions (`.github/workflows/ci.yml`) runs the tests on every pull request.

Writing a new test:

- Put `[Collection(ApiCollection.Name)]` on the class. All classes share one app and one database and run one after another.
- Create data with the helpers in `TestData.cs`. They use random emails and license numbers, so tests don't collide.
- Get a logged-in client with `CreateClientFor(user)`. It builds the token with the app's own token service, so the tests don't hit the login rate limit (10 per 5 minutes).
- After the call, check the database as well, not only the status code.

Known log noise: when two reviews of the same booking arrive together, EF logs a `fail:` entry (`Cannot insert duplicate key ... IX_Reviews_BookingId`). This is expected. The unique index rejects the second one and the API answers 409.

---

## Project structure

```
Controllers/
  Accounts/AuthController.cs
  Admin/AdminOfficeRequestsController.cs, AdminOfficesController.cs, AdminAuditLogsController.cs,
        AdminReviewsController.cs, AdminAdRequestsController.cs, AdminAdsController.cs
  Clients/ClientApiController.cs (base), ClientBookingsController.cs, ClientReviewController.cs,
          ClientReportController.cs, ClientPropertiesController.cs
  Offices/OfficeApiController.cs (base), OfficeProfile/Prices/Schedule/Engineers/Dashboard controllers,
          OfficeRequestsController.cs, OfficeMyReviewsController.cs, OfficeReportController.cs
  Public/OfficesController.cs, OfficeReviewsController.cs, ReportVerifyController.cs,
         AdRequestsController.cs, AdsController.cs
  Shared/ReportPdfController.cs
Data/            AppDbContext.cs (tables and rules), DbSeeder.cs
Dtos/            request and response shapes
Infrastructure/  GlobalExceptionHandler.cs
Migrations/      EF Core migrations
Models/Entities  one class per table
Models/Enums     all enums
Services/        JWT, email-link tokens, OTP, email sender, file storage, OfficeStatusService,
                 report view, PDF and sections, repair costs, ad schedule
Program.cs       configuration checks, services, middleware pipeline
```

The integration tests are in the separate project `Tafaqqad.Api.Tests/`, next to `Tafaqqad.Api/` (see [Tests](#tests)).

---

## Troubleshooting

| Problem | Fix |
|---|---|
| The app won't start: *"Tafaqqad cannot start because of configuration problems"* | Read the list in the message. Usually your User Secrets are missing or `Jwt:Key` is shorter than 32 characters |
| The frontend shows *"تعذّر الاتصال بالخادم"* | Is the API running? Is the frontend port in `Cors:Origins`? Close extra `npm run dev` terminals so Vite uses 5173 |
| 401 on every request | The token expired (120 minutes) or was made with a different `Jwt:Key`. Log in again |
| 429 Too Many Requests | Wait `retryAfterSeconds`, or restart the API during development |
| `Cannot open database "TafaqqadDb"` | Run `Update-Database` |
| `'vite' is not recognized` | Run `npm install` in the frontend folder. If the project is inside OneDrive, move it out and reinstall |
| `npm` is not recognized | Install Node.js LTS and reopen the terminal |
| `Invalid column name 'ReviewerName'` (or any new column) | A migration isn't applied on your database. Run `Update-Database` |
| `dotnet test` says *"Refusing to reset database"* | The test database name must end with `_Tests`. Check `TAFAQQAD_TEST_CONNECTION` |
| `dotnet test` can't connect to SQL Server | The tests use `Server=localhost` by default. With LocalDB, set `TAFAQQAD_TEST_CONNECTION` (see [Tests](#tests)) |
| Visual Studio stops on an exception while testing | That's the debugger. Press F5 to continue, or run with Ctrl+F5 |

---

## Team

| Member | Area |
|---|---|
| Mahmoud (backend A) | Accounts and roles, office onboarding, admin tools, office management, public offices, hardening |
| Backend B | Bookings, payments, inspection reports, AI report, reviews |
| Frontend team | React pages and API linking |

*Graduation project, 2026.*