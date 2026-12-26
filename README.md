# Event Registration Web App

**Live demo:** LIVE_URL

A registration site for college club events, built with **ASP.NET Core 8 MVC** and plain **ADO.NET** (no Entity Framework) on **PostgreSQL**. Dark-themed Razor pages, HTML/CSS/JavaScript on the front end.

To put it online for free (Render + Neon + Brevo), follow **[DEPLOY.md](DEPLOY.md)**.

## Features

- Events list on the home page, an event details page and a registration form per event (name, email, phone, college, department, year 1 to 4).
- Seat limits: a full event shows "Registrations closed" and its form is disabled. One registration per email per event; a repeat gets a friendly message.
- Confirmation email after registering (HTML and plain text) with an `invite.ics` calendar attachment, sent in the background over SMTP with 3 retries. Every attempt's outcome is kept in an email log.
- Contact form; messages are saved for the organisers.
- Admin area at `/admin` (single password): create and edit events, list and search registrations, export them to CSV, resend a confirmation email, read contact messages and the email log.
- `/health` endpoint showing whether the database, SMTP and admin password are configured.
- Hardening for a public URL: antiforgery tokens, honeypot field, per-IP rate limits, request size limit, security headers and CSP, admin login lockout, CSV formula-injection guard, parameterised SQL everywhere.

## Project structure

- `Controllers/`: Home (event list), Events (details, register, confirmation), Contact, Admin.
- `Data/`: the Postgres repository (ADO.NET + Npgsql), connection-string handling, startup schema and seed.
- `Services/`: registration rules, email (composer, `.ics` builder, SMTP sender, background queue), CSV export, admin login.
- `Views/`, `wwwroot/`: Razor pages, CSS and JavaScript.
- `db/schema.sql`: the database schema (applied automatically at startup).
- `tests/EventRegistration.Tests/`: xUnit tests.

## Run it locally

Requirements: .NET 8 SDK and a PostgreSQL database (a free Neon database works, or a local Postgres).

```bash
git clone https://github.com/Viva03/EventRegistration.git
cd EventRegistration
cp .env.example .env    # fill in the values; see DEPLOY.md section 3
set -a; . ./.env; set +a
dotnet run
```

Open the URL it prints. The tables and two sample events are created on first start. Without a database the site still starts and tells you what is missing; `/health` shows the same.

## Tests

```bash
dotnet test
```

Tests that need a real Postgres run only when `TEST_POSTGRES_CONNECTION` is set (for example `Host=localhost;Username=postgres;Password=...;Database=postgres`); GitHub Actions runs them against a Postgres service on every push.
