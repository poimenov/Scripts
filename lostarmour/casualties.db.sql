BEGIN TRANSACTION;
CREATE TABLE IF NOT EXISTS "Casualties" (
	"id"	INTEGER,
	"fullname"	TEXT NOT NULL COLLATE NOCASE,
	"alt_fullname"	TEXT COLLATE NOCASE,
	"rank_id"	INTEGER,
	"conscription_id"	INTEGER,
	"days_from_conscription"	INTEGER,
	"age"	INTEGER,
	"sex"	TEXT,
	"date_of_birth"	DATE,
	"date_of_death"	DATE,
	"date_of_conscription"	DATE,
	"date_of_funeral"	DATE,
	"is_died_from_wounds"	BOOLEAN DEFAULT 0,
	"is_from_decrees"	BOOLEAN DEFAULT 0,
	"death_at"	DATE,
	"region_of_live_id"	INTEGER,
	"region_of_death_id"	INTEGER,
	"region_of_funeral_id"	INTEGER,
	UNIQUE("fullname","death_at"),
	PRIMARY KEY("id" AUTOINCREMENT),
	FOREIGN KEY("conscription_id") REFERENCES "Conscriptions"("id"),
	FOREIGN KEY("rank_id") REFERENCES "Ranks"("id"),
	FOREIGN KEY("region_of_death_id") REFERENCES "Regions"("id"),
	FOREIGN KEY("region_of_funeral_id") REFERENCES "Regions"("id"),
	FOREIGN KEY("region_of_live_id") REFERENCES "Regions"("id")
);
CREATE TABLE IF NOT EXISTS "CasualtiesSources" (
	"casualty_id"	INTEGER NOT NULL,
	"source_id"	INTEGER NOT NULL,
	PRIMARY KEY("casualty_id","source_id"),
	FOREIGN KEY("casualty_id") REFERENCES "Casualties"("id") ON DELETE CASCADE,
	FOREIGN KEY("source_id") REFERENCES "Sources"("id") ON DELETE CASCADE
);
CREATE TABLE IF NOT EXISTS "Conscriptions" (
	"id"	INTEGER,
	"name"	TEXT NOT NULL UNIQUE,
	PRIMARY KEY("id" AUTOINCREMENT)
);
CREATE TABLE IF NOT EXISTS "Ranks" (
	"id"	INTEGER,
	"name"	TEXT NOT NULL UNIQUE,
	PRIMARY KEY("id" AUTOINCREMENT)
);
CREATE TABLE IF NOT EXISTS "Regions" (
	"id"	INTEGER,
	"name"	TEXT NOT NULL UNIQUE,
	PRIMARY KEY("id" AUTOINCREMENT)
);
CREATE TABLE IF NOT EXISTS "Sources" (
	"id"	INTEGER,
	"url"	TEXT NOT NULL UNIQUE,
	PRIMARY KEY("id" AUTOINCREMENT)
);
CREATE INDEX IF NOT EXISTS "idx_casualties_conscription" ON "Casualties" (
	"conscription_id"
);
CREATE INDEX IF NOT EXISTS "idx_casualties_death_at" ON "Casualties" (
	"death_at"
);
CREATE INDEX IF NOT EXISTS "idx_casualties_fullname" ON "Casualties" (
	"fullname"
);
CREATE INDEX IF NOT EXISTS "idx_casualties_rank" ON "Casualties" (
	"rank_id"
);
CREATE INDEX IF NOT EXISTS "idx_casualties_region_death" ON "Casualties" (
	"region_of_death_id"
);
CREATE INDEX IF NOT EXISTS "idx_casualties_region_live" ON "Casualties" (
	"region_of_live_id"
);
CREATE INDEX IF NOT EXISTS "idx_sources_url" ON "Sources" (
	"url"
);
COMMIT;
