PRAGMA application_id = 1112758103;
PRAGMA user_version = 1;

CREATE TABLE DimDate (
    DateKey TEXT PRIMARY KEY NOT NULL,
    Year INTEGER NOT NULL,
    Month INTEGER NOT NULL CHECK (Month BETWEEN 1 AND 12),
    Day INTEGER NOT NULL CHECK (Day BETWEEN 1 AND 31)
);

CREATE TABLE DimCategory (
    CategoryKey INTEGER PRIMARY KEY,
    Name TEXT NOT NULL CHECK (length(trim(Name)) > 0)
);

CREATE TABLE DimStatus (
    StatusKey TEXT PRIMARY KEY NOT NULL CHECK (length(trim(StatusKey)) > 0)
);

CREATE TABLE FactIncident (
    RecordId INTEGER PRIMARY KEY,
    DateKey TEXT NOT NULL REFERENCES DimDate (DateKey),
    CategoryKey INTEGER NOT NULL REFERENCES DimCategory (CategoryKey),
    StatusKey TEXT NOT NULL REFERENCES DimStatus (StatusKey),
    IncidentCount INTEGER NOT NULL DEFAULT 1 CHECK (IncidentCount = 1)
);

CREATE INDEX IX_FactIncident_DateCategory ON FactIncident (DateKey, CategoryKey);

CREATE TABLE RejectedIncident (
    RecordId INTEGER PRIMARY KEY,
    Reason TEXT NOT NULL CHECK (Reason IN ('invalid_date', 'unknown_category', 'invalid_status'))
);
