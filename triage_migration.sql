-- ============================================================
-- Live Triage System Migration
-- Run this if EF Core migration cannot be applied directly.
-- Compatible with PostgreSQL (Supabase / Railway).
-- ============================================================

-- TriageRequests table
CREATE TABLE IF NOT EXISTS "TriageRequests" (
    "Id"                      SERIAL PRIMARY KEY,
    "SessionId"               VARCHAR(36)      NOT NULL,
    "PatientUserId"           VARCHAR(450)     NOT NULL,
    "Symptoms"                TEXT             NOT NULL DEFAULT '',
    "Duration"                VARCHAR(200)     NOT NULL DEFAULT '',
    "Intensity"               INT              NOT NULL DEFAULT 0,
    "Priority"                VARCHAR(50)      NOT NULL DEFAULT '',
    "Specialty"                VARCHAR(150)     NOT NULL DEFAULT '',
    "Status"                  INT              NOT NULL DEFAULT 0,
    "AssignedDoctorId"        INT              NULL,
    "AssignedDoctorUserId"    VARCHAR(450)     NULL,
    "AssignedAt"              TIMESTAMP        NULL,
    "DoctorResponseDeadline"  TIMESTAMP        NULL,
    "TriedDoctorIds"          TEXT             NOT NULL DEFAULT '[]',
    "EscalationCount"         INT              NOT NULL DEFAULT 0,
    "CompletedAt"             TIMESTAMP        NULL,
    "RevenueAmount"           DECIMAL(18,2)    NOT NULL DEFAULT 0,
    "CreatedAt"               TIMESTAMP        NOT NULL DEFAULT NOW(),
    CONSTRAINT "UQ_TriageRequests_SessionId" UNIQUE ("SessionId")
);

CREATE INDEX IF NOT EXISTS "IX_TriageRequests_PatientUserId"  ON "TriageRequests" ("PatientUserId");
CREATE INDEX IF NOT EXISTS "IX_TriageRequests_Status"          ON "TriageRequests" ("Status");
CREATE INDEX IF NOT EXISTS "IX_TriageRequests_AssignedDoctorId" ON "TriageRequests" ("AssignedDoctorId");

-- TriageSessions table (revenue tracking)
CREATE TABLE IF NOT EXISTS "TriageSessions" (
    "Id"                SERIAL PRIMARY KEY,
    "TriageRequestId"   INT             NOT NULL REFERENCES "TriageRequests"("Id") ON DELETE CASCADE,
    "DoctorUserId"      VARCHAR(450)    NOT NULL,
    "PatientUserId"     VARCHAR(450)    NOT NULL,
    "StartedAt"         TIMESTAMP       NOT NULL DEFAULT NOW(),
    "EndedAt"           TIMESTAMP       NULL,
    "DurationMinutes"   INT             NOT NULL DEFAULT 0,
    "TotalRevenue"      DECIMAL(18,2)   NOT NULL DEFAULT 499,
    "DoctorShare"       DECIMAL(18,2)   NOT NULL DEFAULT 299.40,
    "PlatformShare"     DECIMAL(18,2)   NOT NULL DEFAULT 199.60,
    "DoctorPaid"        BOOLEAN         NOT NULL DEFAULT FALSE,
    "CreatedAt"         TIMESTAMP       NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS "IX_TriageSessions_TriageRequestId" ON "TriageSessions" ("TriageRequestId");
CREATE INDEX IF NOT EXISTS "IX_TriageSessions_DoctorUserId"    ON "TriageSessions" ("DoctorUserId");

-- TriageStatus enum values (for reference):
-- 0 = Pending
-- 1 = DoctorAssigned
-- 2 = Escalated
-- 3 = NoDoctorAvailable
-- 4 = Completed
-- 5 = Expired
