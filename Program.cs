using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Microsoft.Playwright;
using HtmlAgilityPack;

// TEST SENARYOSU
List<string> testIsbnList = new List<string>
{

    "9789753638029"
};
foreach (string isbn in testIsbnList)
{
    Console.WriteLine($"=== DEVRİ KİTAP OTOMASYONU BAŞLATILIYOR **{isbn}** ===");
    var scraper = new YenilmezKitapScraper();
    await scraper.KitabiZorlaBulVeCek(isbn);
}


Console.WriteLine("\nİşlem tamamlandı. Çıkmak için bir tuşa basın...");
Console.ReadLine();

// --- 1. DTO (Data Transfer Object) Mimarisi ---
// Devri Kitap API'sinin beklediği JSON yapısını C# sınıfı (Record) ile modelliyoruz
public record BookCreateRequest
{
    [JsonPropertyName("isbn")] public string Isbn { get; init; }
    [JsonPropertyName("title")] public string Title { get; init; }
    [JsonPropertyName("author")] public string Author { get; init; }
    [JsonPropertyName("publisher")] public string Publisher { get; init; }
    [JsonPropertyName("publication_year")] public int PublicationYear { get; init; }
    [JsonPropertyName("page_count")] public int PageCount { get; init; }
    [JsonPropertyName("language")] public string Language { get; init; }
    [JsonPropertyName("description")] public string Description { get; init; }
    [JsonPropertyName("cover_image_url")] public string CoverImageUrl { get; init; }
    [JsonPropertyName("category_id")] public string CategoryId { get; init; }
    [JsonPropertyName("external_api_id")] public string ExternalApiId { get; init; }
}

// --- 2. KAZIYICI VE GÖNDERİCİ SINIF ---
public class YenilmezKitapScraper
{
    // KENDİ API BİLGİLERİN
    private readonly string _apiUrl = "API"; // kitap bilglerinin yükeneceği db için adres
    private readonly string _apiToken = "API_TOKEN"; // kullancıı doğrulama tokeni 
    private readonly string _testCategoryId = "CATEGORY"; // varsa kategori ID

    public async Task KitabiZorlaBulVeCek(string isbn)
    {
        Console.WriteLine($"[1/3] DuckDuckGo'ya sızılıyor (Hayalet Mod): {isbn}");

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = false,
            
        });

        var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36"
        });

        var page = await context.NewPageAsync();
        await page.AddInitScriptAsync("Object.defineProperty(navigator, 'webdriver', {get: () => undefined})");

        string query = $"site:kitapyurdu.com isbn:{isbn}";
        string duckUrl = $"https://duckduckgo.com/?q={Uri.EscapeDataString(query)}";
        string targetUrl = null;

        try
        {
            await page.GotoAsync(duckUrl, new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
            var linkSelector = "a[data-testid='result-title-a']";

            await page.WaitForSelectorAsync(linkSelector, new PageWaitForSelectorOptions { Timeout = 10000 });
            var element = await page.QuerySelectorAsync(linkSelector);

            if (element != null) targetUrl = await element.GetAttributeAsync("href");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"🚨 Sonuç bulunamadı veya Timeout: {ex.Message}");
            return;
        }

        if (string.IsNullOrEmpty(targetUrl)) return;

        Console.WriteLine($"[2/3] Kitapyurdu parçalanıyor: {targetUrl}");

        using var httpClient = new HttpClient();
        httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");

        string detailHtml = await httpClient.GetStringAsync(targetUrl);
        var detailDoc = new HtmlDocument();
        detailDoc.LoadHtml(detailHtml);

        // TEMEL VERİLERİ SÖK
        var titleNode = detailDoc.DocumentNode.SelectSingleNode("//h1[contains(@class, 'pr_header__heading')]");
        var authorNode = detailDoc.DocumentNode.SelectSingleNode("//div[contains(@class, 'pr_producers__manufacturer')]//a[contains(@class, 'pr_producers__link')]");
        var publisherNode = detailDoc.DocumentNode.SelectSingleNode("//div[contains(@class, 'pr_producers__publisher')]//a[contains(@class, 'pr_producers__link')]");
        var summaryNode = detailDoc.DocumentNode.SelectSingleNode("//div[@id='description_text']//span[contains(@class, 'info__text')]");
        var hdImageNode = detailDoc.DocumentNode.SelectSingleNode("//a[contains(@class, 'js-jbox-book-cover')]");

        // DEĞİŞKENLERİ HAZIRLA (API'nin beklediği formatta)
        string title = titleNode?.InnerText.Trim() ?? "Bilinmeyen Başlık";
        string author = authorNode?.InnerText.Trim() ?? "Bilinmeyen Yazar";
        string publisher = publisherNode?.InnerText.Trim() ?? "Bilinmeyen Yayıncı";
        string summaryText = summaryNode != null ? HtmlEntity.DeEntitize(summaryNode.InnerText.Trim()) : "Özet bulunamadı.";
        string hdCoverUrl = hdImageNode?.GetAttributeValue("href", "");

        // DETAYLARI TABLODAN SÜZ (Sayfa Sayısı, Yıl, Dil)
        string scrapedIsbn = isbn;
        int pageCount = 0;
        int pubYear = 0;
        string language = "tr"; // Varsayılan

        var attributeRows = detailDoc.DocumentNode.SelectNodes("//div[@class='attributes']//table//tr");
        if (attributeRows != null)
        {
            foreach (var row in attributeRows)
            {
                var tds = row.SelectNodes("td");
                if (tds != null && tds.Count == 2)
                {
                    string key = HtmlEntity.DeEntitize(tds[0].InnerText).Replace(":", "").Trim();
                    string value = HtmlEntity.DeEntitize(tds[1].InnerText).Replace("\r", "").Replace("\n", "").Trim();

                    if (key == "Sayfa Sayısı") int.TryParse(value, out pageCount);
                    if (key == "Dil") language = value.ToLower().Contains("türkçe") ? "tr" : value.ToLower();
                    if (key == "Yayın Tarihi")
                    {
                        // Örn: 05.02.2025 -> Sadece 2025 kısmını alıyoruz
                        var dateParts = value.Split('.');
                        if (dateParts.Length == 3) int.TryParse(dateParts[2], out pubYear);
                    }
                    if (key == "ISBN") scrapedIsbn = value;
                }
            }
        }

        // --- 3. AŞAMA: DEVRI KITAP API'SINE POST İŞLEMİ ---
        Console.WriteLine($"[3/3] Devri Kitap API'sine ({_apiUrl}) veriler gönderiliyor...");

        var requestBody = new BookCreateRequest
        {
            Isbn = scrapedIsbn,
            Title = title,
            Author = author,
            Publisher = publisher,
            PublicationYear = pubYear == 0 ? DateTime.Now.Year : pubYear, // Yıl okunamadıysa varsayılan
            PageCount = pageCount == 0 ? 1 : pageCount,
            Language = language,
            Description = summaryText,
            CoverImageUrl = hdCoverUrl,
            CategoryId = _testCategoryId,
            ExternalApiId = "kitapyurdu-scraping-service" // İzlenebilirlik için
        };

        using var apiClient = new HttpClient();
        // İŞTE GÜVENLİK BURASI: Token'i Header'a takıyoruz
        apiClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _apiToken);

        //var response = await apiClient.PostAsJsonAsync(_apiUrl, requestBody);

        //if (response.IsSuccessStatusCode)
        //{
        //    Console.WriteLine($"✅ GÖREV TAMAMLANDI! Kitap kendi veritabanına başarıyla eklendi.");
        //}
        //else
        //{
        //    string errorContent = await response.Content.ReadAsStringAsync();
        //    Console.WriteLine($"🚨 API REDDETTİ (Hata Kodu: {response.StatusCode})");
        //    Console.WriteLine($"Detay: {errorContent}");
        //}
    }
}