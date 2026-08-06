<div align="center">
  <h1>🛠️ NexusFolio Geliştirme Yetenekleri (SKILL)</h1>
  <h3>Yapay Zeka ve Geliştiriciler İçin Çalışma Rehberi</h3>
</div>

---

## 🎯 Amacı

Bu **SKILL.md** dosyası, projeyi geliştiren yazılımcılar ve yapay zekalar için mimari güncellemeleri anlatan bir rehber niteliğindedir. Son büyük güncellemeyle proje bir "Portföy & Piyasalar" yan menü (Sidebar) yapısına taşınmıştır.

## 🏗️ Mimari ve Tasarım Kararları

### 1. Modeller (Models)
* **`PortfolioItem.cs`:** Kullanıcının cüzdanına eklediği varlıkları (veritabanındaki Portfolio tablosunu) temsil eder. Kâr/Zarar oranları Dolar (USD) cinsinden bu sınıf içinde hesaplanır.
* **`MarketItem.cs`:** Yatırım fonları/Piyasalar sekmesindeki genel pazar öğelerini temsil eder. `INotifyPropertyChanged` ile donatılmıştır ve `IsFavorite` boolean değeriyle yıldızlanan ögelerin arayüzde (Sarı Yıldız / Gri Yıldız) canlı tetiklenmesini sağlar.

### 2. Veritabanı ve ORM (Services/DatabaseService.cs)
* Veritabanı olarak **SQLite** (`Test.db`) kullanılır.
* Tablolar:
  * `Portfolio`: Kullanıcının sahip olduğu varlıklar. Uygulama başlatıldığında sistem temiz ve bakiyesi 0 olarak gelir (Mock data kaldırıldı).
  * `Favorites`: Piyasalarda yıldızlanarak takip edilen sembolleri (Örn: BTC-USD) tutar.
* **Dapper** kullanılarak yüksek performanslı sorgulama (Query/Execute) yapılır.

### 3. API ve Veri Yönetimi (Services/MarketDataService.cs)
* **Döviz Çevrimi:** Piyasalar evrensel olarak **Dolar (USD)** üzerinden yürütülmektedir. BİST 100 hisseleri (Sonu `.IS` ile bitenler) anlık kur (`TRY=X`) baz alınarak anında Amerikan Dolarına çevrilir. (TRY=X verisi hız için 5 dakikalık cache'de tutulur).
* **Paralel Veri Çekme (Bulk API):** Piyasalar (Fiyatlar) sayfasındaki onlarca yatırım aracının fiyatı, arayüzü dondurmamak için Yahoo Finance `spark?symbols=` API'si kullanılarak tek bir seferde toplu (bulk) olarak çekilir.

### 4. Arayüz ve İş Mantığı (MainWindow.xaml.cs)
* Arayüz (UI) iki ana `Grid` (PortfolioView ve PricesView) üzerinden kontrol edilir, menü butonlarına tıklanınca sadece görünümlerin `Visibility` değerleri değiştirilir (SPA - Single Page Application benzeri yapı).
* API istekleri her **2 saniyede bir** asenkron `DispatcherTimer` ile yenilenir.
* Asenkron istekler sıralı (foreach) değil, eşzamanlı ve hızlandırılmış olarak `Task.WhenAll()` dizilimiyle (Concurrency) çalıştırılır.
* Tablodaki `Favorites` verileri LINQ ile `.OrderByDescending(x => x.IsFavorite)` yapılarak her zaman otomatik olarak en üste pinlenir.

## 🚀 Terminal Komutları

| İşlem | Komut |
| :--- | :--- |
| **Projeyi Derleme** | `dotnet build` |
| **Uygulamayı Çalıştırma** | `dotnet run` |
| **Git Yedekleme** | `git add .` ve `git commit -m "Mesaj"` |
