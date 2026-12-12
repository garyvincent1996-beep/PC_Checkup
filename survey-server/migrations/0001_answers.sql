-- One row per finished survey. Nothing here identifies a person or computer.
CREATE TABLE answers (
  id INTEGER PRIMARY KEY,
  day TEXT NOT NULL,
  age TEXT NOT NULL,
  experience TEXT NOT NULL,
  usage TEXT NOT NULL,
  app_version TEXT NOT NULL
);
