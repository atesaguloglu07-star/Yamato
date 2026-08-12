"""Portföy veritabanının şemasını ve satır sayılarını gösteren yardımcı betik.

Veritabanı proje klasöründe DEĞİL, kullanıcının kendi uygulama klasöründe tutulur
(%LOCALAPPDATA%\\NexusFolio\\portfolio.db). Böylece yatırım verisi yanlışlıkla
git deposuna girip herkese açık bir repoya gönderilemez.

Kullanım:
    python check_db.py              # varsayılan konumu okur
    python check_db.py <yol>        # belirtilen veritabanını okur
"""

import os
import sqlite3
import sys


def default_db_path():
    local_app_data = os.environ.get("LOCALAPPDATA") or os.path.expanduser("~")
    return os.path.join(local_app_data, "NexusFolio", "portfolio.db")


def check_db(path):
    if not os.path.exists(path):
        print(f"Veritabanı bulunamadı: {path}")
        print("Uygulamayı bir kez çalıştırırsanız veritabanı oluşturulur.")
        return 1

    print(f"Veritabanı: {path}\n")

    try:
        conn = sqlite3.connect(f"file:{path}?mode=ro", uri=True)
    except sqlite3.Error as error:
        print(f"Veritabanı açılamadı: {error}")
        return 1

    try:
        cursor = conn.cursor()
        cursor.execute(
            "SELECT name, sql FROM sqlite_master "
            "WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name;"
        )
        tables = cursor.fetchall()

        if not tables:
            print("Veritabanında henüz bir tablo yok (Boş).")
            return 0

        for table_name, schema in tables:
            # Satır sayısı gösterilir, satırların kendisi DEĞİL:
            # bu betiğin çıktısı yanlışlıkla paylaşılırsa portföy açığa çıkmasın.
            cursor.execute(f'SELECT COUNT(*) FROM "{table_name}"')
            row_count = cursor.fetchone()[0]

            print(f"Tablo Adı: {table_name}  ({row_count} satır)")
            print(f"Şema (SQL): {schema}")
            print("-" * 40)

        return 0
    except sqlite3.Error as error:
        print(f"Hata oluştu: {error}")
        return 1
    finally:
        conn.close()


if __name__ == "__main__":
    db_path = sys.argv[1] if len(sys.argv) > 1 else default_db_path()
    sys.exit(check_db(db_path))
