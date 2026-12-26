-- Event Registration schema (PostgreSQL 14+; tested target: Neon Postgres).
-- Idempotent: the app runs this file at every startup, so every statement
-- must be safe to run again on an existing database.

CREATE TABLE IF NOT EXISTS events (
    id            INTEGER GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    title         VARCHAR(150)  NOT NULL,
    description   VARCHAR(4000) NOT NULL,
    venue         VARCHAR(200)  NOT NULL,
    starts_at     TIMESTAMPTZ   NOT NULL,
    ends_at       TIMESTAMPTZ   NOT NULL,
    capacity      INTEGER       NOT NULL,
    is_published  BOOLEAN       NOT NULL DEFAULT TRUE,
    created_at    TIMESTAMPTZ   NOT NULL DEFAULT now(),
    updated_at    TIMESTAMPTZ   NOT NULL DEFAULT now(),
    CONSTRAINT ck_events_capacity CHECK (capacity BETWEEN 1 AND 100000),
    CONSTRAINT ck_events_times CHECK (ends_at > starts_at)
);

CREATE INDEX IF NOT EXISTS ix_events_starts_at ON events (starts_at);

CREATE TABLE IF NOT EXISTS registrations (
    id          BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    event_id    INTEGER      NOT NULL REFERENCES events (id) ON DELETE CASCADE,
    name        VARCHAR(100) NOT NULL,
    -- Stored trimmed and lower-cased by the app, so the unique key is case-insensitive.
    email       VARCHAR(150) NOT NULL,
    phone       VARCHAR(20)  NOT NULL,
    college     VARCHAR(200) NOT NULL,
    department  VARCHAR(100) NOT NULL,
    year        SMALLINT     NOT NULL,
    created_at  TIMESTAMPTZ  NOT NULL DEFAULT now(),
    -- Random code in the attendee's confirmation link; see Registration.ConfirmationCode.
    confirmation_code  VARCHAR(32) NOT NULL,
    CONSTRAINT uq_registrations_event_email UNIQUE (event_id, email),
    CONSTRAINT ck_registrations_year CHECK (year BETWEEN 1 AND 4)
);

-- Databases created before confirmation links existed: add the column and give every
-- older registration a code (32 hex characters from gen_random_uuid, built in since PG 13).
ALTER TABLE registrations ADD COLUMN IF NOT EXISTS confirmation_code VARCHAR(32);
UPDATE registrations SET confirmation_code = replace(gen_random_uuid()::text, '-', '') WHERE confirmation_code IS NULL;
ALTER TABLE registrations ALTER COLUMN confirmation_code SET NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_registrations_confirmation_code ON registrations (confirmation_code);

CREATE TABLE IF NOT EXISTS contact_messages (
    id          BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name        VARCHAR(100)  NOT NULL,
    email       VARCHAR(150)  NOT NULL,
    message     VARCHAR(1000) NOT NULL,
    created_at  TIMESTAMPTZ   NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_contact_messages_created_at ON contact_messages (created_at DESC);

CREATE TABLE IF NOT EXISTS email_log (
    id               BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    registration_id  BIGINT        NULL REFERENCES registrations (id) ON DELETE SET NULL,
    recipient        VARCHAR(150)  NOT NULL,
    subject          VARCHAR(300)  NOT NULL,
    status           VARCHAR(20)   NOT NULL,
    attempts         INTEGER       NOT NULL DEFAULT 0,
    error            VARCHAR(1000) NULL,
    created_at       TIMESTAMPTZ   NOT NULL DEFAULT now(),
    CONSTRAINT ck_email_log_status CHECK (status IN ('sent', 'failed', 'skipped'))
);

CREATE INDEX IF NOT EXISTS ix_email_log_created_at ON email_log (created_at DESC);
CREATE INDEX IF NOT EXISTS ix_email_log_registration ON email_log (registration_id);

-- ASP.NET Core data-protection keys, so login cookies and form tokens survive restarts
-- (Render's free plan restarts the app after every idle spell).
CREATE TABLE IF NOT EXISTS data_protection_keys (
    id             INTEGER GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    friendly_name  VARCHAR(200) NULL,
    xml            TEXT         NOT NULL,
    created_at     TIMESTAMPTZ  NOT NULL DEFAULT now()
);
