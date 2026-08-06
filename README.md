<div align="center">
  <h1>📉 NexusFolio</h1>
  <h3>Borsa, Kripto ve Emtia Gerçek Zamanlı Takip Sistemi</h3>
  <p>Modern yan menü (sidebar) destekli, USD tabanlı finansal portföy ve piyasa yönetim arayüzü.</p>
</div>

---

## 🚀 Proje Hakkında

**NexusFolio** (eski adıyla Borsa Real-Time Takip Sistemi), kişisel portföyünüzü ve global piyasaları tek bir ekrandan gerçek zamanlı takip etmenizi sağlayan şık bir masaüstü uygulamasıdır. 
Uygulamanın mimarisi bütünüyle **Dolar (USD)** bazlı çalışacak şekilde kurgulanmıştır. BİST 100 hisseleri (THYAO, ASELS vb.) anlık Dolar kuruna (`TRY=X`) bölünerek otomatik olarak USD cinsinden gösterilir.

## ✨ Öne Çıkan Özellikler

* 🧭 **Modern Yan Menü (Sidebar):** Portföy ve Canlı Piyasalar arasında akıcı geçiş sağlayan yeni nesil arayüz.
* 💼 **Sıfır Bakiye Portföy Sistemi:** Uygulama tamamen size ait, sıfırdan başlar. Kendi işlemlerinizi (alım fiyatı/miktar) ekleyip silebilirsiniz.
* 📊 **Kapsamlı Piyasa Takibi:** Kripto paralar (BTC, ETH, SOL vb.), BİST 100 hisseleri, ABD Hisseleri (Apple, NVIDIA) ve Emtialar (Altın, Gümüş) tek bir "Yatırım Fonları" sayfasında.
* ⭐ **Favori (Yıldızlama) Sistemi:** Listeden takip etmek istediğiniz varlıkları yıldızlayabilirsiniz. Favoriye alınanlar kalıcı olarak kaydedilir ve her zaman listenin en üstünde yer alır.
* ⚡ **Yüksek Performans:** 2 saniyede bir çalışan asenkron (paralel) API istekleriyle donma yapmadan kesintisiz güncellenir. Arayüzünüz asla kilitlenmez.

## 🛠 Kullanılan Teknolojiler

* **Ön Yüz (UI):** C#, WPF (.NET 9.0)
* **Veritabanı:** SQLite & Dapper ORM
* **Veri Kaynağı:** Yahoo Finance API (Bulk Spark API & Chart API)
* **Asenkron Mimari:** `Task.WhenAll` ile aynı anda onlarca verinin paralel (concurrent) çekilmesi.

## 💻 Nasıl Çalıştırılır?

1. Terminali açın ve proje dizinine gidin:
   ```bash
   cd BorsaTakipUI
   ```
2. Uygulamayı derleyip çalıştırmak için:
   ```bash
   dotnet run
   ```
