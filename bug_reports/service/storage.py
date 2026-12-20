"""SQLite schema, transactional metadata counters, and storage helpers."""
import sqlite3
from contextlib import contextmanager
from pathlib import Path

STATUSES = ('new', 'triaged', 'in_progress', 'fixed', 'closed')


@contextmanager
def connect_db(database):
    db = sqlite3.connect(database, timeout=10, isolation_level=None)
    db.row_factory = sqlite3.Row
    try:
        try:
            yield db
        except BaseException:
            if db.in_transaction:
                db.execute('ROLLBACK')
            raise
        else:
            if db.in_transaction:
                db.execute('COMMIT')
    finally:
        db.close()


def init_schema(database):
    Path(database).parent.mkdir(parents=True, exist_ok=True)
    with connect_db(database) as db:
        db.execute('PRAGMA journal_mode=WAL')
        db.execute('''CREATE TABLE IF NOT EXISTS reports(
          id TEXT PRIMARY KEY, receipt_hash TEXT NOT NULL, payload_hash TEXT NOT NULL,
          created INTEGER NOT NULL, updated INTEGER NOT NULL, status TEXT NOT NULL,
          title TEXT NOT NULL, description TEXT NOT NULL, contact TEXT NOT NULL,
          version TEXT NOT NULL, platform TEXT NOT NULL, logs TEXT NOT NULL, image BLOB)''')
        db.execute('CREATE INDEX IF NOT EXISTS reports_created ON reports(created)')
        db.execute('CREATE INDEX IF NOT EXISTS reports_status_created ON reports(status, created DESC, id)')
        db.execute('''CREATE TABLE IF NOT EXISTS route_statistics(
          day INTEGER NOT NULL, version TEXT NOT NULL, service TEXT NOT NULL,
          mode TEXT NOT NULL, outcome TEXT NOT NULL, transport TEXT NOT NULL,
          duration TEXT NOT NULL, attempts INTEGER NOT NULL, probes_passed INTEGER NOT NULL,
          apply_failures INTEGER NOT NULL,
          PRIMARY KEY(day,version,service,mode,outcome,transport,duration))''')
        db.execute('''CREATE TABLE IF NOT EXISTS reports_meta(
          id INTEGER PRIMARY KEY CHECK(id=1),
          report_count INTEGER NOT NULL,
          total_bytes INTEGER NOT NULL)''')
    init_meta_and_triggers(database)


def init_meta_and_triggers(database):
    with connect_db(database) as db:
        db.execute('BEGIN IMMEDIATE')
        meta = db.execute('SELECT 1 FROM reports_meta WHERE id=1').fetchone()
        if meta is None:
            row = db.execute('''
                SELECT count(*), coalesce(sum(length(cast(logs AS blob)) + length(cast(description AS blob)) + coalesce(length(image), 0)), 0)
                FROM reports
            ''').fetchone()
            db.execute('INSERT INTO reports_meta(id, report_count, total_bytes) VALUES(1, ?, ?)', (row[0], row[1]))
        db.execute('''CREATE TRIGGER IF NOT EXISTS reports_meta_ai AFTER INSERT ON reports
        BEGIN
          UPDATE reports_meta
          SET report_count = report_count + 1,
              total_bytes = total_bytes + length(cast(NEW.logs AS blob)) + length(cast(NEW.description AS blob)) + coalesce(length(NEW.image), 0)
          WHERE id = 1;
        END''')
        db.execute('''CREATE TRIGGER IF NOT EXISTS reports_meta_ad AFTER DELETE ON reports
        BEGIN
          UPDATE reports_meta
          SET report_count = MAX(0, report_count - 1),
              total_bytes = MAX(0, total_bytes - (length(cast(OLD.logs AS blob)) + length(cast(OLD.description AS blob)) + coalesce(length(OLD.image), 0)))
          WHERE id = 1;
        END''')
        db.execute('''CREATE TRIGGER IF NOT EXISTS reports_meta_au AFTER UPDATE OF logs, description, image ON reports
        BEGIN
          UPDATE reports_meta
          SET total_bytes = MAX(0, total_bytes
              - (length(cast(OLD.logs AS blob)) + length(cast(OLD.description AS blob)) + coalesce(length(OLD.image), 0))
              + (length(cast(NEW.logs AS blob)) + length(cast(NEW.description AS blob)) + coalesce(length(NEW.image), 0)))
          WHERE id = 1;
        END''')


def recalc_meta(database):
    with connect_db(database) as db:
        db.execute('BEGIN IMMEDIATE')
        row = db.execute('''
            SELECT count(*), coalesce(sum(length(cast(logs AS blob)) + length(cast(description AS blob)) + coalesce(length(image), 0)), 0)
            FROM reports
        ''').fetchone()
        db.execute(
            'INSERT INTO reports_meta(id, report_count, total_bytes) VALUES(1, ?, ?) '
            'ON CONFLICT(id) DO UPDATE SET report_count=excluded.report_count, total_bytes=excluded.total_bytes',
            (row[0], row[1]),
        )
        return row[0], row[1]
