-- Admin Route Key table migration
-- Run this once against your production database

CREATE TABLE IF NOT EXISTS "AdminRouteKeys" (
    "Id"            SERIAL PRIMARY KEY,
    "Key"           VARCHAR(64) NOT NULL,
    "CreatedAt"     TIMESTAMP WITHOUT TIME ZONE NOT NULL DEFAULT NOW(),
    "LastRotatedAt" TIMESTAMP WITHOUT TIME ZONE
);

-- Seed an initial random key (replace value or let the app auto-generate on first boot)
-- The app will auto-insert one on startup if the table is empty.
