# Deploying Event Registration

Deploying is optional: the app runs fine on your own computer (see the README). If you do want it online, everything here is free and needs no credit card: Render (app), Neon (Postgres), Brevo (email).

## 1. Architecture

1. One ASP.NET Core 8 MVC app in a Docker container on a **Render free web service** (server-rendered pages, no separate frontend).
2. It stores events, registrations, contact messages, the email log and its cookie keys in **Neon Postgres** (ADO.NET + Npgsql, parameterised SQL, schema in `db/schema.sql` applied automatically at startup).
3. After a registration is saved, a background worker sends the confirmation email with an `invite.ics` calendar file through **SMTP** (Brevo on Render; Gmail also works where its ports are open), retrying 3 times and logging each result.
4. `/admin` (one password from `ADMIN_PASSWORD`) creates, edits and deletes events, lists, searches and removes registrations, exports CSV, resends emails, and shows contact messages and the email log.
5. Every registration gets a personal confirmation link (`/registrations/{code}`) where the attendee can see it again or cancel it until the event starts.
6. `/health` reports database, SMTP and admin status; Render uses it as the health check.

## 2. Accounts to create

| Service | What for | Sign up |
|---|---|---|
| GitHub | Hosts the repo Render builds from | You already have it |
| Neon | Free Postgres database | neon.com, "Sign up" (GitHub login works) |
| Brevo | Free SMTP (300 emails/day) | brevo.com, "Sign up free" |
| Render | Free hosting for the Docker app | render.com, "Get Started" (GitHub login works) |

Gmail is optional: only for running the app on your own computer (Render's free plan blocks Gmail's SMTP ports).

## 3. Environment variables

All of these are set on the **Render web service** (Dashboard > your service > Environment). For a local run, copy `.env.example` to `.env` or export them in your shell.

| Variable | Required | Value / where it comes from |
|---|---|---|
| `DATABASE_URL` | yes | Neon > your project > **Connect** > copy the connection string (`postgresql://...neon.tech/neondb?sslmode=require...`). The app converts it and always uses SSL. |
| `ADMIN_PASSWORD` | yes, for /admin | Make one up: long and random, **at least 12 characters** (a password manager can generate it). Unset or shorter = admin area off. |
| `Smtp__Host` | yes, for email | `smtp-relay.brevo.com` (prefilled by render.yaml) |
| `Smtp__Port` | yes, for email | `2525` on Render free (prefilled). Locally you can use 587. |
| `Smtp__User` | yes, for email | Brevo > top-right menu > **SMTP & API** > **SMTP** tab > "Login" (looks like `xxxx@smtp-brevo.com`) |
| `Smtp__Password` | yes, for email | Same page > **Generate a new SMTP key** > copy the key (shown once) |
| `Smtp__From` | yes, for email | The sender address. Must be a **verified sender** in Brevo (Brevo > Senders, Domains & Dedicated IPs > Senders). |
| `Smtp__FromName` | no | Name shown as sender (prefilled `Founders Club Events`) |
| `SITE_NAME` | no | Site title (prefilled `Founders Club Events`) |
| `EVENT_TIMEZONE` | no | Time zone for showing and entering event times (prefilled `Asia/Kolkata`) |
| `ASPNETCORE_ENVIRONMENT` | no | `Production` (prefilled; also the Docker default) |
| `PUBLIC_BASE_URL` | no | Public site URL for email links (event page and the attendee's confirmation link). Leave empty on Render: it uses Render's own `RENDER_EXTERNAL_URL`. |
| `CONTACT_EMAIL`, `CONTACT_PHONE`, `CONTACT_ADDRESS` | no | Shown in the footer and on the contact page. Unset keeps the built-in defaults; `-` hides a line. |
| `ConnectionStrings__DefaultConnection` | no | Alternative to `DATABASE_URL`; wins if both are set. |
| `Smtp__Security` | no | `auto` (default: port 465 = TLS on connect, other ports = STARTTLS required), `starttls`, `ssl`, `none` (local test servers only) |
| `SEED_SAMPLE_EVENTS` | no | `true` by default: on first run with an empty `events` table, two sample events are created. Set `false` to skip. |
| `CORS_ALLOWED_ORIGINS` | no | Empty by default (no cross-origin access). Comma-separated origins, never `*`. |
| `FORWARDED_HOPS` | no | `1` by default; see Security. |
| `FORCE_HTTPS_REDIRECT` | no | `false` by default (Render already redirects to HTTPS). |

Gmail instead of Brevo (local runs or paid hosting only): `Smtp__Host=smtp.gmail.com`, `Smtp__Port=587`, `Smtp__User` = your Gmail address, `Smtp__Password` = a Google **App Password** (Google Account > Security > 2-Step Verification must be on > App passwords), `Smtp__From` = the same Gmail address. No code change.

## 4. Deploy, click by click

**Before you start:** make sure the branch you want to deploy is merged into `main` on GitHub.

### Neon (database)
1. Sign in at neon.com > **New project**.
2. Name it `event-registration`, keep the default Postgres version, region **AWS Asia Pacific (Singapore)** (same region as the Render service). **Create**.
3. On the project dashboard click **Connect**. Keep database `neondb` and the default role. Copy the connection string. This is `DATABASE_URL`. (Pooled or direct both work.)
4. Nothing else to do: the app creates the tables and two sample events on its first start.

### Brevo (email)
1. Sign up at brevo.com (free plan) and confirm your email.
2. **Senders, Domains & Dedicated IPs > Senders > Add a sender**: enter the name and the address you want emails to come from; click the link Brevo emails you. This address is `Smtp__From`.
3. Top-right menu > **SMTP & API** > **SMTP** tab: note the **Login** (`Smtp__User`), then **Generate a new SMTP key**, name it `render`, copy it (`Smtp__Password`). Server `smtp-relay.brevo.com`, port `2525`.
4. If Brevo asks you to complete your profile or activate transactional sending, do that first; until then it may refuse to send.

### Render (app)
Option A, Blueprint (recommended, auto-deploys on every push to `main`):
1. render.com > **New +** > **Blueprint**.
2. **Connect GitHub** and allow access to the `EventRegistration` repo. Pick it; branch `main`.
3. Render reads `render.yaml` and shows the `event-registration` service (Docker, Free, Singapore). Fill in the values it asks for: `DATABASE_URL`, `ADMIN_PASSWORD`, `Smtp__User`, `Smtp__Password`, `Smtp__From`.
4. **Apply**. The first build takes about 5 to 10 minutes. When it says **Live**, copy the `https://...onrender.com` URL.

Option B, public repo URL without connecting GitHub:
1. render.com > **New +** > **Web Service** > **Public Git Repository**, paste `https://github.com/vivabaranwal/EventRegistration`, **Connect**.
2. Language **Docker**, branch `main`, region **Singapore**, instance type **Free**.
3. **Environment Variables**: add every "yes" variable from section 3 plus `Smtp__Host=smtp-relay.brevo.com` and `Smtp__Port=2525`.
4. **Advanced** > Health Check Path `/health`. **Deploy Web Service**.
5. Note: services created from a public repo URL **do not auto-deploy on push**. After each push, open the service and click **Manual Deploy > Deploy latest commit**.

Finally, put the URL in `README.md` (the "Live demo" line).

## 5. Check it works

URLs (replace `APP` with your Render URL):
- `APP/health` should show `"status":"ok"`, database `ready`, SMTP and admin enabled. If something is missing it says which variable.
- `APP/` lists the events. `APP/admin` asks for the admin password.

3-step smoke test:
1. Open `APP/`, pick the sample workshop, **Register** with your own email. You land on your confirmation page ("A confirmation email with a calendar invite is on its way to ..."). Within a minute the email arrives with `invite.ics` and a "View or cancel your registration" link (check spam the first time).
2. Register again with the same email: you get "This email is already registered for this event". In `/admin`, edit the event and set capacity to the number already registered: the public page now shows **Registrations closed** and the form is disabled.
3. In `/admin`, open the event's **Registrations**, search your name, click **Export CSV**, and look at **Email log** (status `sent`). Set the capacity back afterwards.

If the email does not arrive: `/admin/email-log` shows the SMTP error; fix the variable and use **Resend email**.

## 6. Decisions

- **Docker on Render, Postgres on Neon, Brevo SMTP on port 2525.** Render's free web services block outbound SMTP ports 25, 465 and 587 (since September 2025), so Gmail cannot send from there. Brevo also listens on 2525. The code is plain SMTP, so switching provider is only a change of variables.
- **Schema at startup, in the background.** The app starts serving immediately and retries the database with backoff, so a missing or sleeping Neon database never causes a crash loop. The schema file is idempotent (`IF NOT EXISTS`); an advisory lock stops two instances applying it at once.
- **`/health` always returns HTTP 200** while the process runs, with `"status":"degraded"` and the reason when something is not configured. A 503 would make Render fail the deploy and restart the app in a loop. It does not query the database on every call, so Render's health checks don't keep Neon awake.
- **Capacity is enforced inside one transaction** that locks the event row (`SELECT ... FOR UPDATE`), and duplicates by the `UNIQUE (event_id, email)` key. Emails are stored trimmed and lower-cased, so the duplicate check ignores case.
- **Registration closes when an event starts**, as well as when it is full. Unpublished events are hidden.
- **Confirmation links instead of accounts.** Each registration stores a random 128-bit code; `/registrations/{code}` shows it and lets the attendee cancel until the event starts, which frees the seat. The page is sent with `Cache-Control: no-store` and `Referrer-Policy: no-referrer`. Older rows get a code when the schema runs.
- **Emails are queued in memory.** If the app restarts before a queued email is sent, the registration is still saved; use **Resend email** in /admin. Retries: 3, after 2 s, 10 s and 30 s.
- **Times are entered and shown in `EVENT_TIMEZONE` (default Asia/Kolkata)** and stored in UTC; the calendar invite uses UTC.
- **Cookie keys are stored in Postgres** (`data_protection_keys`), so a free-plan restart doesn't sign the admin out or break open forms.
- **Admin password minimum of 12 characters**; shorter values keep the admin area off. Five wrong passwords from one IP lock that IP out for 15 minutes.
- **The register form posts to `/events/{id}/register`**; the old `/Registration/Register` URL redirects to the home page. The fake "500+ attendees" stats block on the old home page was removed; the footer keeps your contact details.
- **The honeypot** quietly drops bot submissions (the bot sees a normal redirect).
- **`render.yaml` prefills the non-secret values** (SMTP host and port, names, time zone) and marks the five secrets `sync: false`.
- **Not verified here:** the Docker image was not built on this machine (no Docker daemon). The same `dotnet publish` command was run and the published app was started with no settings (health answered, pages showed "not configured" messages) and against a local Postgres 16 with a local SMTP test sink (registration, duplicate, full event, email with invite.ics, admin login, CSV export). The CI workflow builds the image and checks `/health` on every push.
- **.NET 8** was kept as asked. Microsoft's support for .NET 8 ended in November 2026; moving to .NET 10 later is a small change (target framework and the two Docker image tags) but was not tested here.

## 7. Free-tier limits

- **Render free web service:** spins down after 15 minutes without traffic; the next visit waits about a minute while it starts. 750 free instance hours per workspace per month (enough for one service running all month). Outbound SMTP ports 25/465/587 are blocked (use 2525). No persistent disk (the app doesn't need one).
- **Neon free:** 100 compute-unit hours per project per month and about 0.5 to 1 GB of storage per project (check neon.com/pricing for current numbers); the database suspends after 5 minutes idle and wakes in under a second on the next query. Plenty for club events.
- **Brevo free:** 300 emails per day. Beyond that, emails wait in Brevo's queue or are dropped; the email log shows failures and you can resend the next day.
- **Rate limits in the app** (per IP, per minute): 10 registration posts, 5 contact posts, 10 admin login attempts, 30 admin changes, 300 requests overall. Students on one college Wi-Fi share an IP; raise `RateLimits__RegisterPerMinute` if a registration drive hits the limit.

## Security

What is protected, and how:
- **Secrets** come only from environment variables; nothing secret is in the repo or its history (full-history scan done, see the PR). `.env` files are git-ignored. Error messages never echo the connection string.
- **Input validation:** typed form models with length limits on every field, a year range, a phone pattern, and no control characters in single-line fields (blocks email header injection). Invalid input gets a 400 page with the messages; full or duplicate gets 409; unknown event 404.
- **SQL:** every query is parameterised; search wildcards are escaped. No string-built SQL.
- **Output escaping:** Razor encodes every value on public and admin pages; the email HTML encodes every user value; email headers strip control characters; the CSV export quotes every cell and prefixes cells starting with `=`, `+`, `-`, `@` (and tab/CR) with `'`.
- **Forms:** antiforgery tokens on every POST (global filter), honeypot field on register and contact.
- **Abuse limits:** per-IP rate limits on every POST that writes to the database or sends email, with a friendly 429 page; 64 KB request body limit in Kestrel and in middleware (413).
- **Admin:** one password compared in constant time, per-IP lockout after 5 failures, HttpOnly SameSite=Strict cookie (Secure on HTTPS), 8-hour sliding session. Unauthenticated admin requests redirect to the login page.
- **Headers:** CSP (everything from `'self'` only, no inline scripts or styles, `frame-ancestors 'none'`, `form-action 'self'`), X-Content-Type-Options nosniff, X-Frame-Options DENY, Referrer-Policy, Permissions-Policy, HSTS on HTTPS, no Server header.
- **CORS:** none by default; only listed origins if `CORS_ALLOWED_ORIGINS` is set, and `*` is ignored.
- **Production mode:** generic error pages with a reference id, no stack traces, no developer exception page, no Swagger (the app has no API docs).
- **Dependencies:** `dotnet list package --vulnerable --include-transitive` reports none; CI fails on a high or critical one.

What is knowingly not covered:
- Rate limits and the login lockout are in memory, per instance, and reset on restart.
- The client IP comes from `X-Forwarded-For` (rightmost `FORWARDED_HOPS` entries). If Render puts more than one proxy in front of the app, all visitors could share one rate-limit bucket; if the admin dashboard ever seems to rate-limit everyone together, try `FORWARDED_HOPS=2`.
- A confirmation link works for whoever has it (like any magic link). It only shows and cancels that one registration.
- No CAPTCHA; the honeypot and rate limits stop simple bots only.
- Registrants' data is readable by anyone with the admin password; there is one shared admin account and no audit log.
- The app has no LLM features and no file uploads, so prompt-injection and upload rules don't apply.
