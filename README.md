# Event Registration

A registration site for college club events: students browse upcoming events, register in a minute and get a personal confirmation link; organisers manage events and attendees in a small admin area.

Built with **ASP.NET Core 8 MVC**, plain **ADO.NET** (Npgsql, no Entity Framework) and **PostgreSQL**. The pages are server-rendered Razor views styled with Bootstrap 5; the few bits of JavaScript are optional enhancements, and every form works without them.

## What it does

**For attendees**

- **Events list** on the home page: date, time, venue, a seat meter and a clear status (seats left, full, closed).
- **Event page** with the description and a register button, or the reason registration is closed.
- **Registration form** (name, email, phone, college, department, year) with inline validation messages. One registration per email per event; a repeat gets a friendly message instead of a second seat.
- **Confirmation link.** After registering you land on `/registrations/{code}`, a page that keeps working after a refresh or on another device. It shows your details and lets you **cancel** until the event starts, which frees the seat for someone else.
- **Confirmation email** (when SMTP is set up): HTML and plain text, the confirmation link and an `invite.ics` calendar file, sent in the background with 3 retries.
- **Contact form**; messages are saved for the organisers.

**For organisers (`/admin`, one shared password)**

- Dashboard with every event, seats taken and status (open, full, started, draft).
- Create, edit and delete events. Unpublished events stay hidden from the public site. Capacity can't drop below the number already registered.
- Per-event registrations: search, export to CSV, resend a confirmation email, remove a registration.
- Contact messages (newest first, with a reply link) and an email log showing what was sent, failed or skipped.

**Behind the scenes**

- Seats are taken inside one database transaction, so two people can never get the last seat.
- Works with **no email configured**: registrations are saved, attendees see their confirmation link on screen, and each email is recorded as `skipped` in the email log.
- `/health` reports whether the database, SMTP and admin password are configured.
- Hardening: antiforgery tokens, honeypot fields, per-IP rate limits, request size limit, a strict Content-Security-Policy (only the site's own files; no inline scripts or styles), admin login lockout, CSV formula-injection guard, parameterised SQL everywhere.

## Run it locally

You need the **.NET 8 SDK** and a **PostgreSQL** database (a local Postgres 14+ or a free Neon database).

1. Create an empty database, for example with a local Postgres:

   ```bash
   createdb events
   ```

2. Copy the example settings and fill them in:

   ```bash
   cp .env.example .env
   ```

   - `ConnectionStrings__DefaultConnection`: your database, e.g. `Host=localhost;Port=5432;Database=events;Username=postgres;Password=...`. A Neon `postgres://` URL in `DATABASE_URL` works too.
   - `ADMIN_PASSWORD`: make one up, at least 12 characters. This is the password for `/admin`.
   - SMTP is optional; leave the `Smtp__*` lines commented out to run without email.

   `.env` is git-ignored. Never commit real passwords.

3. Load the settings and start the app:

   ```bash
   set -a; . ./.env; set +a
   dotnet run
   ```

4. Open the URL it prints (normally `http://localhost:5000`). The tables and two sample events are created on first start (set `SEED_SAMPLE_EVENTS=false` to skip them).

To sign in as an organiser, open `/admin` and enter the `ADMIN_PASSWORD` you set. If it is unset or shorter than 12 characters, the admin area stays switched off and the login page says why.

Without a database the site still starts and each page explains what is missing; `/health` shows the same.

Other optional settings (site name, time zone, contact details shown in the footer, public URL for email links) are listed in `.env.example` and in [DEPLOY.md](DEPLOY.md#3-environment-variables).

## Tests

```bash
dotnet test
```

The suite covers the registration rules, validation, email and calendar output, security headers and limits, and end-to-end flows through the real app with an in-memory repository: registering, the confirmation link, cancelling, admin create/edit/delete, removing registrations, contact messages, and a check that every link on every page resolves.

Tests that need a real Postgres (schema, upgrade of an older database, atomic seat limits, deletes) run only when `TEST_POSTGRES_CONNECTION` is set:

```bash
TEST_POSTGRES_CONNECTION="Host=localhost;Port=5432;Username=postgres;Password=...;Database=postgres" dotnet test
```

Each run creates and drops its own temporary database. GitHub Actions runs the full suite, including these, against a Postgres service on every push and pull request.

## Project structure

- `Controllers/`: Home (event list), Events (details, register), Registrations (confirmation link, cancel), Contact, Admin.
- `Data/`: the Postgres repository (ADO.NET + Npgsql), connection-string handling, startup schema and seed data.
- `Services/`: registration and cancellation rules, email (composer, `.ics` builder, SMTP sender, background queue), CSV export, admin login.
- `Infrastructure/`: flash messages, inline SVG icons, security headers, rate limits, the database error page.
- `Views/`, `wwwroot/`: Razor pages, `css/site.css`, `js/site.js`; Bootstrap and jQuery Validation are vendored in `wwwroot/lib`.
- `db/schema.sql`: the database schema, applied automatically at startup (safe to re-run; it also upgrades older databases).
- `tests/EventRegistration.Tests/`: xUnit tests.

## Deploying (optional)

The app does not need to be online to be used or developed. If you want to host it for free (Render + Neon + Brevo), [DEPLOY.md](DEPLOY.md) walks through it step by step.
