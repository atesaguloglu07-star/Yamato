import sqlite3

def check_db():
    try:
        conn = sqlite3.connect('Test.db')
        cursor = conn.cursor()
        cursor.execute("SELECT name, sql FROM sqlite_master WHERE type='table';")
        tables = cursor.fetchall()
        
        if not tables:
            print("Veritabanında henüz bir tablo yok (Boş).")
        else:
            for table_name, schema in tables:
                print(f"Tablo Adı: {table_name}")
                print(f"Şema (SQL): {schema}")
                print("-" * 40)
        conn.close()
    except Exception as e:
        print(f"Hata oluştu: {e}")

if __name__ == "__main__":
    check_db()
