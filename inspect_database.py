"""Prints the schema and row counts of the portfolio database.

The database does NOT live in the project folder — it is kept in the user's own
application folder (%LOCALAPPDATA%\\NexusFolio\\portfolio.db). That way investment
data cannot end up in the git repository and be pushed to a public repo by
accident. See DATABASE.md for the full map.

Usage:
    python inspect_database.py           # reads the default location
    python inspect_database.py <path>    # reads a specific database
"""

import os
import sqlite3
import sys


def default_db_path():
    local_app_data = os.environ.get("LOCALAPPDATA") or os.path.expanduser("~")
    return os.path.join(local_app_data, "NexusFolio", "portfolio.db")


def inspect(path):
    if not os.path.exists(path):
        print(f"Database not found: {path}")
        print("Run the app once and it will be created.")
        return 1

    print(f"Database: {path}\n")

    try:
        conn = sqlite3.connect(f"file:{path}?mode=ro", uri=True)
    except sqlite3.Error as error:
        print(f"Could not open the database: {error}")
        return 1

    try:
        cursor = conn.cursor()
        cursor.execute(
            "SELECT name, sql FROM sqlite_master "
            "WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name;"
        )
        tables = cursor.fetchall()

        if not tables:
            print("The database has no tables yet (empty).")
            return 0

        for table_name, schema in tables:
            # Row COUNTS are printed, never the rows themselves: if this output is
            # shared by accident, the portfolio stays private.
            cursor.execute(f'SELECT COUNT(*) FROM "{table_name}"')
            row_count = cursor.fetchone()[0]

            print(f"Table: {table_name}  ({row_count} rows)")
            print(f"Schema: {schema}")
            print("-" * 40)

        return 0
    except sqlite3.Error as error:
        print(f"Error: {error}")
        return 1
    finally:
        conn.close()


if __name__ == "__main__":
    db_path = sys.argv[1] if len(sys.argv) > 1 else default_db_path()
    sys.exit(inspect(db_path))
