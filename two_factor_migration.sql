-- Two-Factor Authentication (TOTP) migration
-- Run this against your production database

ALTER TABLE "AspNetUsers"
    ADD COLUMN IF NOT EXISTS "TwoFactorSecretKey"      TEXT,
    ADD COLUMN IF NOT EXISTS "TwoFactorSetupComplete"   BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN IF NOT EXISTS "TwoFactorRecoveryCodes"   TEXT;
