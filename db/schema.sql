-- Precedent DocGen job store. Target: Amazon Aurora MySQL 3 (MySQL 8.0 compatible).
-- Design notes
--   * generation_job holds current state only; job_event is an append-only audit trail of every transition.
--   * Matter data is NOT stored here: it lives in S3 (input_key), encrypted at rest, so the database never holds
--     client personal information and rows stay small.
--   * UUIDs stored as CHAR(36) for readability; BINARY(16) with UUID_TO_BIN(id, 1) is the optimisation if volume grows.

CREATE TABLE template (
  id            VARCHAR(100)  NOT NULL PRIMARY KEY,
  name          VARCHAR(200)  NOT NULL,
  file_key      VARCHAR(500)  NOT NULL,           -- S3 key of the .docx precedent
  source        VARCHAR(500)  NOT NULL,           -- provenance and licence (e.g. CC BY 4.0)
  is_active     BOOLEAN       NOT NULL DEFAULT TRUE,
  created_at    DATETIME(3)   NOT NULL DEFAULT (UTC_TIMESTAMP(3))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE generation_job (
  id                CHAR(36)      NOT NULL PRIMARY KEY,
  template_id       VARCHAR(100)  NOT NULL,
  status            ENUM('Pending','Processing','Completed','Failed') NOT NULL,
  input_key         VARCHAR(500)  NOT NULL,       -- S3 key of the matter JSON (claim check)
  output_key        VARCHAR(500)  NULL,           -- S3 key of the generated .docx
  output_file_name  VARCHAR(255)  NULL,
  delivery_options  JSON          NULL,           -- OneDrive folder / Outlook / Gmail draft recipients
  attempts          INT           NOT NULL DEFAULT 0,
  created_at        DATETIME(3)   NOT NULL,
  updated_at        DATETIME(3)   NOT NULL,
  CONSTRAINT fk_job_template FOREIGN KEY (template_id) REFERENCES template (id),
  INDEX ix_job_status_updated (status, updated_at)   -- "stuck in Processing for > N minutes" sweeps
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE job_event (
  id          BIGINT        NOT NULL AUTO_INCREMENT PRIMARY KEY,
  job_id      CHAR(36)      NOT NULL,
  event_type  VARCHAR(40)   NOT NULL,             -- created | processing | completed | failed | transient_error
  detail      TEXT          NULL,
  created_at  DATETIME(3)   NOT NULL,
  CONSTRAINT fk_event_job FOREIGN KEY (job_id) REFERENCES generation_job (id) ON DELETE CASCADE,
  INDEX ix_event_job (job_id, id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE job_delivery (
  id          BIGINT        NOT NULL AUTO_INCREMENT PRIMARY KEY,
  job_id      CHAR(36)      NOT NULL,
  channel     VARCHAR(20)   NOT NULL,             -- onedrive | outlook | gmail
  reference   VARCHAR(2048) NOT NULL,             -- webUrl or draft id returned by the API
  created_at  DATETIME(3)   NOT NULL,
  CONSTRAINT fk_delivery_job FOREIGN KEY (job_id) REFERENCES generation_job (id) ON DELETE CASCADE,
  UNIQUE KEY ux_delivery_job_channel (job_id, channel)  -- at most one draft per channel per job
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

INSERT INTO template (id, name, file_key, source) VALUES
  ('mutual-nda-cover-page', 'Mutual Non-Disclosure Agreement - Cover Page', 'templates/mutual-nda-cover-page.docx',
   'Modified from the Common Paper Mutual NDA v1.0 cover page, CC BY 4.0'),
  ('engagement-letter-costs-disclosure-nsw', 'Engagement Letter with Costs Disclosure (NSW)',
   'templates/engagement-letter-costs-disclosure-nsw.docx',
   'Original precedent; Legal Profession Uniform Law (NSW) s 170, s 174');
