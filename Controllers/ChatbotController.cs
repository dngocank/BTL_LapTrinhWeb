using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using BTL_PTTKYC.Data;
using BTL_PTTKYC.Models;

namespace BTL_PTTKYC.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class ChatbotController : ControllerBase
    {
        private readonly ILogger<ChatbotController> _logger;
        private readonly IConfiguration _configuration;
        private readonly ProductRepository _productRepo;
        private readonly PromotionRepository _promotionRepo;
        private static readonly HttpClient _httpClient = new HttpClient();

        public ChatbotController(
            ILogger<ChatbotController> logger,
            IConfiguration configuration,
            ProductRepository productRepo,
            PromotionRepository promotionRepo)
        {
            _logger = logger;
            _configuration = configuration;
            _productRepo = productRepo;
            _promotionRepo = promotionRepo;
        }

        public class ChatbotRequest
        {
            [JsonProperty("message")]
            public string Message { get; set; } = string.Empty;

            [JsonProperty("history")]
            public List<ChatbotMessageItem>? History { get; set; }
        }

        public class ChatbotMessageItem
        {
            [JsonProperty("role")]
            public string Role { get; set; } = "user";

            [JsonProperty("content")]
            public string Content { get; set; } = string.Empty;
        }

        [HttpPost("chat")]
        public async Task<IActionResult> Chat([FromBody] ChatbotRequest request)
        {
            if (string.IsNullOrWhiteSpace(request?.Message))
            {
                return BadRequest(new { success = false, error = "Nội dung tin nhắn không được để trống." });
            }

            string userMessage = request.Message.Trim();
            var history = request.History ?? new List<ChatbotMessageItem>();

            // 1. Thử chuyển tiếp (proxy) tới NodeJS KittyBot Microservice (Port 3001) nếu đang chạy
            string microserviceUrl = _configuration["Groq:MicroserviceUrl"] ?? "http://localhost:3001";
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3.5));
                var proxyPayload = JsonConvert.SerializeObject(new
                {
                    message = userMessage,
                    history = history
                });
                var content = new StringContent(proxyPayload, Encoding.UTF8, "application/json");
                var response = await _httpClient.PostAsync($"{microserviceUrl.TrimEnd('/')}/api/chat", content, cts.Token);

                if (response.IsSuccessStatusCode)
                {
                    var responseJson = await response.Content.ReadAsStringAsync();
                    var jsonObj = JObject.Parse(responseJson);
                    return Ok(jsonObj);
                }
            }
            catch (Exception ex)
            {
                _logger.LogInformation("NodeJS Microservice ({Url}) chưa khởi động hoặc timeout ({Msg}). Chuyển sang bộ máy C# nội tại.", microserviceUrl, ex.Message);
            }

            // 2. TỰ ĐỘNG DỰ PHÒNG CẤP CAO TRONG ASP.NET CORE (C# Direct AI + Rule-Based Database Engine)
            // Lấy danh sách sản phẩm & khuyến mãi từ Database PhoneStoreDB
            List<ProductViewModel> allProducts = new List<ProductViewModel>();
            try
            {
                allProducts = _productRepo.GetAllProducts();
            }
            catch (Exception dbEx)
            {
                _logger.LogWarning("Không thể lấy danh sách sản phẩm từ DB: {Msg}", dbEx.Message);
            }

            var promotions = new List<PromotionModel>();
            try
            {
                promotions = _promotionRepo.GetActivePromotions();
            }
            catch { }

            string apiKey = (Environment.GetEnvironmentVariable("GROQ_API_KEY") ?? _configuration["Groq:ApiKey"] ?? string.Empty).Trim();
            string model = _configuration["Groq:Model"] ?? "qwen/qwen3.8-27b";

            // Nếu có Groq API Key -> Gọi thẳng Groq Cloud API từ C#
            if (!string.IsNullOrEmpty(apiKey) && !apiKey.StartsWith("gsk_your"))
            {
                try
                {
                    var aiReply = await CallGroqDirectAsync(apiKey, model, userMessage, history, allProducts, promotions);
                    if (!string.IsNullOrEmpty(aiReply))
                    {
                        return Ok(new
                        {
                            success = true,
                            reply = aiReply,
                            engine = $"Groq Online AI ({model}) - ASP.NET Direct",
                            tier = 1,
                            timestamp = DateTime.UtcNow.ToString("o")
                        });
                    }
                }
                catch (Exception groqEx)
                {
                    _logger.LogWarning("Lỗi gọi trực tiếp Groq API từ C#: {Msg}", groqEx.Message);
                }
            }

            // 3. Fallback Tầng 2: C# Rule-Based Engine (Offline 0đ, truy vấn trực tiếp CSDL PhoneStoreDB)
            string offlineReply = GenerateRuleBasedReply(userMessage, allProducts, promotions);
            return Ok(new
            {
                success = true,
                reply = offlineReply,
                engine = "KittyBot Rule-Based Engine (ASP.NET Core Offline 0đ)",
                tier = 2,
                timestamp = DateTime.UtcNow.ToString("o")
            });
        }

        [HttpGet("health")]
        public IActionResult Health()
        {
            bool dbOk = false;
            try
            {
                var brands = _productRepo.GetBrands();
                dbOk = brands != null;
            }
            catch { }

            string apiKey = (Environment.GetEnvironmentVariable("GROQ_API_KEY") ?? _configuration["Groq:ApiKey"] ?? string.Empty).Trim();

            return Ok(new
            {
                status = "OK",
                service = "KittyBot ASP.NET Core Integrated Assistant",
                database = dbOk ? "Connected" : "Disconnected",
                groqConfigured = !string.IsNullOrEmpty(apiKey) && !apiKey.StartsWith("gsk_your"),
                model = _configuration["Groq:Model"] ?? "qwen/qwen3.8-27b",
                microserviceUrl = _configuration["Groq:MicroserviceUrl"] ?? "http://localhost:3001",
                timestamp = DateTime.UtcNow.ToString("o")
            });
        }

        private async Task<string?> CallGroqDirectAsync(
            string apiKey,
            string model,
            string userMessage,
            List<ChatbotMessageItem> history,
            List<ProductViewModel> products,
            List<PromotionModel> promotions)
        {
            // Xây dựng ngữ cảnh sản phẩm tóm tắt từ CSDL thực tế để AI đọc hiểu
            var sbContext = new StringBuilder();
            sbContext.AppendLine("Bạn là KittyBot ✦ - Chuyên viên tư vấn công nghệ và thiết bị di động chính thức tại hệ thống KittyPhone (chuỗi bán lẻ điện thoại cao cấp).");
            sbContext.AppendLine("NHIỆM VỤ: Tư vấn thân thiện, nhiệt tình, am hiểu sâu về điện thoại. Khách quan theo nhu cầu và ngân sách của khách hàng.");
            sbContext.AppendLine("Dưới đây là thông tin THỰC TẾ trong kho hàng của KittyPhone (hãy ưu tiên dựa trên dữ liệu này để tư vấn chính xác giá và tồn kho):");
            
            // Lọc ra các sản phẩm tiêu biểu để đưa vào context (ưu tiên Smartphone trước + đại diện các nhóm khác, đã khử trùng lặp)
            var activeProducts = DeduplicateCleanProducts(products.Where(p => p.IsActive));

            var sampleSmartphones = activeProducts
                .Where(p => p.CategoryId == 1)
                .OrderByDescending(p => p.SellingPrice)
                .Take(18);
            var sampleTablets = activeProducts.Where(p => p.CategoryId == 2).Take(3);
            var sampleAccessories = activeProducts.Where(p => p.CategoryId == 3).Take(5);
            var sampleWatches = activeProducts.Where(p => p.CategoryId == 4).Take(2);

            foreach (var p in sampleSmartphones.Concat(sampleTablets).Concat(sampleAccessories).Concat(sampleWatches))
            {
                sbContext.AppendLine($"- [{p.CategoryName}] {p.ProductName} | Hãng: {p.BrandName} | Giá: {p.SellingPrice:N0}đ | Kho: {p.Quantity} máy (Trạng thái: {p.StockStatus})");
            }

            if (promotions.Count > 0)
            {
                sbContext.AppendLine("Khuyến mãi hiện hành tại cửa hàng:");
                foreach (var promo in promotions.Take(5))
                {
                    sbContext.AppendLine($"- {promo.PromotionName}: Giảm {promo.DiscountPercent}% | {promo.Description}");
                }
            }

            sbContext.AppendLine("QUY TẮC:");
            sbContext.AppendLine("1. Luôn trả lời bằng tiếng Việt lịch thiệp, dễ thương, chuyên nghiệp, sử dụng icon công nghệ (📱, ⚡, 🎮, 📸, 🔋, 💰, 🛒).");
            sbContext.AppendLine("2. In đậm **tên máy**, **giá bán**, cấu hình chính.");
            sbContext.AppendLine("3. Nhắc đến chính sách: Bảo hành 12 tháng chính hãng, 1 đổi 1 trong 30 ngày, trả góp 0% tại KittyPhone khi phù hợp.");

            var messages = new List<object>
            {
                new { role = "system", content = sbContext.ToString() }
            };

            foreach (var h in history.TakeLast(6))
            {
                messages.Add(new { role = h.Role, content = h.Content });
            }
            messages.Add(new { role = "user", content = userMessage });

            var payload = new
            {
                model = model,
                messages = messages,
                temperature = 0.6,
                max_tokens = 1024
            };

            using var requestMsg = new HttpRequestMessage(HttpMethod.Post, "https://api.groq.com/openai/v1/chat/completions");
            requestMsg.Headers.Add("Authorization", $"Bearer {apiKey}");
            requestMsg.Content = new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json");

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var response = await _httpClient.SendAsync(requestMsg, cts.Token);
            var responseString = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Groq API returned error: {StatusCode} - {Body}", response.StatusCode, responseString);
                return null;
            }

            var resultObj = JObject.Parse(responseString);
            var reply = resultObj["choices"]?[0]?["message"]?["content"]?.ToString();
            return reply?.Trim();
        }

        private string GenerateRuleBasedReply(string message, List<ProductViewModel> products, List<PromotionModel> promotions)
        {
            string lower = message.ToLowerInvariant();

            // 1. Chào hỏi
            if (Regex.IsMatch(lower, @"^(xin chào|chào|hello|hi|alo|chào shop|hey|bắt đầu)"))
            {
                return "Chào bạn! Mình là **KittyBot ✦** - Chuyên viên tư vấn công nghệ tại **KittyPhone**.\n\n" +
                       "Mình có thể hỗ trợ bạn ngay:\n" +
                       "- 📱 **Gợi ý chọn điện thoại** theo ngân sách và nhu cầu (Chơi game, chụp ảnh đẹp, pin trâu...)\n" +
                       "- ⚡ **Tra cứu cấu hình & tồn kho thực tế** tại cửa hàng\n" +
                       "- 🎁 **Cập nhật khuyến mãi & voucher giảm giá** mới nhất.\n\n" +
                       "Bạn đang quan tâm dòng máy nào hoặc có tầm giá dự kiến bao nhiêu để mình tư vấn ngay nhé! 🛒✨";
            }

            // 2. Khuyến mãi / Voucher
            if (Regex.IsMatch(lower, @"(khuyến mãi|khuyen mai|voucher|giảm giá|giam gia|ưu đãi|uu dai|quà|qua tang)"))
            {
                if (promotions.Count == 0)
                {
                    return "🎁 Hiện tại KittyPhone đang áp dụng chính sách **Bảo hành chính hãng 12 tháng**, **1 đổi 1 trong 30 ngày**, **hỗ trợ trả góp 0%** và **miễn phí giao hàng toàn quốc** cho mọi đơn hàng điện thoại!";
                }

                var sb = new StringBuilder("🎁 **CÁC CHƯƠNG TRÌNH KHUYẾN MÃI ĐANG DIỄN RA TẠI KITTYPHONE:**\n\n");
                foreach (var promo in promotions.Take(4))
                {
                    sb.AppendLine($"- **{promo.PromotionName}** (Giảm tới **{promo.DiscountPercent}%**)");
                    if (!string.IsNullOrEmpty(promo.Description))
                    {
                        sb.AppendLine($"  *{promo.Description}*");
                    }
                }
                sb.AppendLine("\nBạn muốn mua dòng máy nào để mình áp dụng mức giảm giá tốt nhất cho bạn nhé!");
                return sb.ToString();
            }

            // 2.5 Chính sách bảo hành / Trả góp / Giao hàng
            if (Regex.IsMatch(lower, @"(bảo hành|bao hanh|đổi trả|doi tra|1 đổi 1|sửa chữa|sua chua|trả góp|tra gop)") &&
                !Regex.IsMatch(lower, @"(mua|tư vấn|gợi ý|giá|triệu|tr\b|củ\b|k\b)"))
            {
                return "🛡️ **CHÍNH SÁCH BẢO HÀNH & HỖ TRỢ TẠI KITTYPHONE:**\n\n" +
                       "- ✅ **Bảo hành chính hãng 12 tháng** toàn quốc.\n" +
                       "- 🔄 **1 đổi 1 trong 30 ngày** nếu có lỗi phần cứng từ nhà sản xuất.\n" +
                       "- 💳 **Hỗ trợ trả góp 0% lãi suất**, duyệt nhanh chỉ cần CCCD.\n" +
                       "- 🔍 Bạn có thể tra cứu tình trạng bảo hành theo IMEI/SĐT ngay tại mục **Tracking Bảo hành** trên thanh menu!";
            }

            if (Regex.IsMatch(lower, @"(giao hàng|giao hang|ship|vận chuyển|van chuyen|địa chỉ|dia chi|hotline|liên hệ|lien he)") &&
                !Regex.IsMatch(lower, @"(mua|tư vấn|gợi ý|điện thoại|tai nghe|ipad|watch)"))
            {
                return "🚚 **THÔNG TIN GIAO HÀNG & LIÊN HỆ KITTYPHONE:**\n\n" +
                       "- 📦 **Miễn phí giao hàng toàn quốc** cho đơn hàng đạt điều kiện, giao nhanh nội thành.\n" +
                       "- 📞 **Hotline hỗ trợ 24/7:** `0396166509`.\n" +
                       "- 🧾 Xuất hóa đơn VAT điện tử đầy đủ, kiểm tra hàng trước khi thanh toán.";
            }

            var cleanActiveProducts = DeduplicateCleanProducts(products.Where(p => p.IsActive));

            // 3. Kiểm tra người dùng hỏi máy cụ thể (VD: iPhone 15, Galaxy S25, AirPods Max...)
            var exactMatched = cleanActiveProducts
                .Where(p => lower.Contains(p.ProductName.ToLowerInvariant()))
                .Take(3)
                .ToList();

            if (exactMatched.Count > 0)
            {
                var sb = new StringBuilder("📱 **THÔNG TIN SẢN PHẨM BẠN ĐANG QUAN TÂM TẠI KITTYPHONE:**\n\n");
                foreach (var p in exactMatched)
                {
                    sb.AppendLine($"- **{p.ProductName}**");
                    sb.AppendLine($"  💰 Giá niêm yết: **{p.SellingPrice:N0}đ**");
                    sb.AppendLine($"  📦 Tình trạng kho: **{(p.Quantity > 0 ? $"Còn hàng ({p.Quantity} máy)" : "Tạm hết hàng")}**");
                    if (!string.IsNullOrEmpty(p.OverviewDescription))
                    {
                        var shortDesc = p.OverviewDescription.Length > 150 ? p.OverviewDescription.Substring(0, 150) + "..." : p.OverviewDescription;
                        sb.AppendLine($"  ⚡ {shortDesc}");
                    }
                    sb.AppendLine();
                }
                sb.AppendLine("🛡️ *Cam kết sản phẩm mới 100% chính hãng, bảo hành 12 tháng, 1 đổi 1 trong 30 ngày. Hỗ trợ trả góp 0% lãi suất.*");
                return sb.ToString();
            }

            // 4. Phân tích Danh mục, Loại sản phẩm con (Sub-Type), Hãng, Ngân sách và Nhu cầu
            int targetCategoryId = DetectTargetCategoryId(lower);
            var (subTypeLabel, subTypeKeywords) = DetectSubType(lower, targetCategoryId);
            string? matchedBrand = DetectBrand(lower);
            var (minPrice, maxPrice) = ParsePriceRange(lower);

            bool isCameraIntent = Regex.IsMatch(lower, @"(chụp ảnh|chup anh|chụp hình|chup hinh|camera|quay phim|quay video|sống ảo|song ao|zoom)");
            bool isGamingIntent = Regex.IsMatch(lower, @"(chơi game|choi game|cày game|cay game|gaming|hiệu năng|hieu nang|chip|fps|liên quân|lien quan|genshin|pubg)");
            bool isBatteryIntent = Regex.IsMatch(lower, @"(pin trâu|pin trau|pin khủng|pin khung|dung lượng pin|pin lớn|pin lon|sạc nhanh|sac nhanh)");
            bool isBudgetIntent = Regex.IsMatch(lower, @"(giá rẻ|gia re|học sinh|hoc sinh|sinh viên|sinh vien|bình dân|binh dan|rẻ nhất|re nhat|tiết kiệm|tiet kiem)");

            // Lọc theo danh mục + loại sản phẩm con (VD: hỏi "tai nghe" thì chỉ giữ tai nghe, không lẫn bàn phím/ốp lưng)
            var baseProducts = cleanActiveProducts.Where(p => p.CategoryId == targetCategoryId).ToList();
            if (subTypeKeywords.Length > 0)
            {
                var subFiltered = baseProducts
                    .Where(p => subTypeKeywords.Any(kw => p.ProductName.Contains(kw, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                if (subFiltered.Count > 0)
                {
                    baseProducts = subFiltered;
                }
            }

            var filtered = baseProducts.AsEnumerable();
            if (!string.IsNullOrEmpty(matchedBrand))
            {
                filtered = filtered.Where(p =>
                    (p.BrandName ?? string.Empty).Contains(matchedBrand, StringComparison.OrdinalIgnoreCase) ||
                    p.ProductName.Contains(matchedBrand, StringComparison.OrdinalIgnoreCase));
            }
            if (minPrice.HasValue)
            {
                filtered = filtered.Where(p => p.SellingPrice >= minPrice.Value);
            }
            if (maxPrice.HasValue)
            {
                filtered = filtered.Where(p => p.SellingPrice <= maxPrice.Value);
            }

            var filteredList = filtered.ToList();

            // 5. Nếu có sản phẩm khớp điều kiện -> chấm điểm theo nhu cầu và sắp xếp
            if (filteredList.Count > 0)
            {
                var ranked = RankProductsByIntent(filteredList, lower, isCameraIntent, isGamingIntent, isBatteryIntent, isBudgetIntent)
                    .Take(5)
                    .ToList();

                return FormatRecommendationReply(ranked, subTypeLabel, isCameraIntent, isGamingIntent, isBatteryIntent, isBudgetIntent, minPrice, maxPrice);
            }

            // 6. Nếu lọc theo ngân sách/hãng bị rỗng -> giữ nguyên loại sản phẩm đang hỏi (subType/category) và gợi ý các mẫu giá gần nhất
            if ((minPrice.HasValue || maxPrice.HasValue || !string.IsNullOrEmpty(matchedBrand)) && baseProducts.Count > 0)
            {
                var fallbackPool = baseProducts.AsEnumerable();
                if (!string.IsNullOrEmpty(matchedBrand))
                {
                    var brandPool = fallbackPool.Where(p => (p.BrandName ?? string.Empty).Contains(matchedBrand, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (brandPool.Count > 0) fallbackPool = brandPool;
                }

                decimal targetAnchor = maxPrice ?? minPrice ?? 0m;
                var nearest = targetAnchor > 0
                    ? fallbackPool.OrderBy(p => Math.Abs(p.SellingPrice - targetAnchor)).Take(4).ToList()
                    : fallbackPool.OrderBy(p => p.SellingPrice).Take(4).ToList();

                var sb = new StringBuilder();
                sb.AppendLine($"Hiện tại kho KittyPhone chưa có mẫu **{subTypeLabel}** nào đúng sát mức bạn tìm, nhưng bạn có thể tham khảo các mẫu **{subTypeLabel} giá gần nhất** sau:\n");
                AppendProductItems(sb, nearest);
                sb.AppendLine("\n🎯 Bạn muốn mình điều chỉnh tầm giá hoặc xem thêm mẫu khác không ạ?");
                return sb.ToString();
            }

            // 7. Trường hợp chung chung
            return "Dạ KittyBot đã ghi nhận câu hỏi của bạn! Để KittyBot tư vấn chính xác nhất, bạn có thể cho mình biết thêm:\n" +
                   "1. **Loại sản phẩm & Ngân sách** (VD: điện thoại dưới 10 triệu, tai nghe tầm 1 triệu, iPad...)?\n" +
                   "2. **Thương hiệu yêu thích** (Apple, Samsung, Xiaomi, OPPO, Baseus...)?\n" +
                   "3. **Nhu cầu chính** (Cày game, chụp ảnh đẹp, pin trâu, chống ồn...)?\n\n" +
                   "KittyBot sẽ tra cứu kho hàng và đề xuất sản phẩm ưng ý nhất cho bạn ngay nhé! 🛒✨";
        }

        private static List<ProductViewModel> DeduplicateCleanProducts(IEnumerable<ProductViewModel> source)
        {
            return source
                .GroupBy(p => NormalizeKey(p.ProductName))
                .Select(g => g.OrderBy(p => IsLikelyMojibake(p.ProductName) ? 1 : 0).ThenBy(p => p.ProductId).First())
                .ToList();
        }

        private static bool IsLikelyMojibake(string text)
        {
            return text.Contains("Ă") || text.Contains("á»") || text.Contains("Ä") || text.Contains("Ã");
        }

        private static string NormalizeKey(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            var normalized = text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(normalized.Length);
            foreach (var ch in normalized)
            {
                var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch);
                if (cat != System.Globalization.UnicodeCategory.NonSpacingMark)
                {
                    // Giữ chữ cái & số để gom nhóm cả bản ghi bị lỗi font
                    if (char.IsLetterOrDigit(ch))
                        sb.Append(ch == 'đ' ? 'd' : ch);
                }
            }
            return sb.ToString();
        }

        private static int DetectTargetCategoryId(string lower)
        {
            if (Regex.IsMatch(lower, @"(ốp|op lung|cáp|củ sạc|dây sạc|sạc nhanh|adapter|tai nghe|airpod|phụ kiện|phu kien|chuột|bàn phím|ban phim|bút cảm ứng|pencil)"))
                return 3; // Accessory
            if (Regex.IsMatch(lower, @"(ipad|tablet|máy tính bảng|may tinh bang)"))
                return 2; // Tablet
            if (Regex.IsMatch(lower, @"(watch|đồng hồ|dong ho|smartwatch)"))
                return 4; // Smartwatch
            return 1; // Smartphone (default)
        }

        private static (string label, string[] keywords) DetectSubType(string lower, int categoryId)
        {
            if (categoryId == 3)
            {
                if (Regex.IsMatch(lower, @"(tai nghe|airpod|earphone|headphone)"))
                    return ("Tai nghe", ["tai nghe", "airpods"]);
                if (Regex.IsMatch(lower, @"(ốp|op lung|case)"))
                    return ("Ốp lưng", ["ốp lưng"]);
                if (Regex.IsMatch(lower, @"(cáp|củ sạc|dây sạc|sạc|adapter)"))
                    return ("Cáp & Củ sạc", ["cáp sạc", "củ sạc"]);
                if (Regex.IsMatch(lower, @"(bàn phím|ban phim|keyboard)"))
                    return ("Bàn phím", ["bàn phím", "keyboard"]);
                if (Regex.IsMatch(lower, @"(bút|pencil)"))
                    return ("Bút cảm ứng", ["bút", "pencil"]);
                return ("Phụ kiện", []);
            }

            if (categoryId == 2)
            {
                if (lower.Contains("ipad")) return ("iPad", ["ipad"]);
                return ("Máy tính bảng", []);
            }

            if (categoryId == 4)
            {
                if (lower.Contains("apple watch")) return ("Apple Watch", ["apple watch"]);
                return ("Đồng hồ thông minh", []);
            }

            return ("Điện thoại", []);
        }

        private static string? DetectBrand(string lower)
        {
            if (lower.Contains("iphone") || lower.Contains("ipad") || lower.Contains("airpod") || lower.Contains("apple") || Regex.IsMatch(lower, @"\bip\b")) return "Apple";
            if (lower.Contains("samsung") || lower.Contains("galaxy")) return "Samsung";
            if (lower.Contains("xiaomi") || lower.Contains("redmi") || lower.Contains("poco")) return "Xiaomi";
            if (lower.Contains("oppo") || lower.Contains("reno")) return "OPPO";
            if (lower.Contains("vivo")) return "Vivo";
            if (lower.Contains("baseus")) return "Baseus";
            if (lower.Contains("havit")) return "Havit";
            return null;
        }

        private static (decimal? minPrice, decimal? maxPrice) ParsePriceRange(string lower)
        {
            static decimal UnitMultiplier(string unit) =>
                unit is "k" or "nghin" or "nghìn" or "ngàn" ? 1_000m : 1_000_000m;

            var rangeMatch = Regex.Match(lower, @"(\d+(?:[.,]\d+)?)\s*(tr|triệu|trieu|củ|m|k|nghìn|nghin|ngàn)?\s*(?:-|đến|tới)\s*(\d+(?:[.,]\d+)?)\s*(tr|triệu|trieu|củ|m|k|nghìn|nghin|ngàn)\b");
            if (rangeMatch.Success &&
                decimal.TryParse(rangeMatch.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal minVal) &&
                decimal.TryParse(rangeMatch.Groups[3].Value.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal maxVal))
            {
                string unit2 = rangeMatch.Groups[4].Value;
                string unit1 = string.IsNullOrEmpty(rangeMatch.Groups[2].Value) ? unit2 : rangeMatch.Groups[2].Value;
                decimal p1 = minVal * UnitMultiplier(unit1);
                decimal p2 = maxVal * UnitMultiplier(unit2);
                return (Math.Min(p1, p2), Math.Max(p1, p2));
            }

            var underMatch = Regex.Match(lower, @"(dưới|duoi|<|thấp hơn|tối đa|ko quá|không quá|kinh phí|kinh phi|ngân sách|ngan sach|tài chính|tai chinh)\s*(?:tầm|tam|khoảng|khoang)?\s*(\d+(?:[.,]\d+)?)\s*(tr|triệu|trieu|củ|m|k|nghìn|nghin|ngàn)\b");
            if (underMatch.Success &&
                decimal.TryParse(underMatch.Groups[2].Value.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal underVal))
            {
                return (null, underVal * UnitMultiplier(underMatch.Groups[3].Value));
            }

            var overMatch = Regex.Match(lower, @"(trên|tren|>|từ|tu|cao hơn)\s*(\d+(?:[.,]\d+)?)\s*(tr|triệu|trieu|củ|m|k|nghìn|nghin|ngàn)\b");
            if (overMatch.Success &&
                decimal.TryParse(overMatch.Groups[2].Value.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal overVal))
            {
                return (overVal * UnitMultiplier(overMatch.Groups[3].Value), null);
            }

            var aroundMatch = Regex.Match(lower, @"(tầm|tam|khoảng|khoang|cỡ|co|quanh)\s*(\d+(?:[.,]\d+)?)\s*(tr|triệu|trieu|củ|m|k|nghìn|nghin|ngàn)\b");
            if (aroundMatch.Success &&
                decimal.TryParse(aroundMatch.Groups[2].Value.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal aroundVal))
            {
                decimal center = aroundVal * UnitMultiplier(aroundMatch.Groups[3].Value);
                return (Math.Max(0m, center * 0.8m), center * 1.2m);
            }

            // Ngân sách đơn lẻ đứng riêng (VD: "có 10tr", "máy 15 triệu", "tai nghe 500k") -> hiểu là tối đa mức đó
            var singleBudgetMatch = Regex.Match(lower, @"(\d+(?:[.,]\d+)?)\s*(tr|triệu|trieu|củ|m|k|nghìn|nghin|ngàn)\b");
            if (singleBudgetMatch.Success &&
                decimal.TryParse(singleBudgetMatch.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal singleVal))
            {
                return (null, singleVal * UnitMultiplier(singleBudgetMatch.Groups[2].Value));
            }

            return (null, null);
        }

        private static IEnumerable<ProductViewModel> RankProductsByIntent(
            List<ProductViewModel> items,
            string lowerQuery,
            bool isCamera,
            bool isGaming,
            bool isBattery,
            bool isBudget)
        {
            if (isBudget && !isCamera && !isGaming)
            {
                return items.OrderBy(p => p.SellingPrice);
            }

            return items
                .OrderByDescending(p => ScoreProduct(p, lowerQuery, isCamera, isGaming, isBattery))
                .ThenByDescending(p => p.SellingPrice);
        }

        private static int ScoreProduct(ProductViewModel p, string lowerQuery, bool isCamera, bool isGaming, bool isBattery)
        {
            int score = p.Quantity > 0 ? 10 : 0;
            string nameLower = p.ProductName.ToLowerInvariant();
            string text = $"{nameLower} {(p.Description ?? string.Empty).ToLowerInvariant()}";

            string[] specificKeywords =
            [
                "ốp lưng", "cáp sạc", "củ sạc", "tai nghe", "bàn phím", "bút",
                "chống ồn", "anc", "bluetooth", "không dây", "chụp tai",
                "16 pro max", "15 pro max", "s25 ultra", "pro max", "ultra"
            ];
            foreach (var kw in specificKeywords)
            {
                if (lowerQuery.Contains(kw) && text.Contains(kw))
                    score += 40;
            }

            if (isCamera)
            {
                if (p.ProductName.Contains("Pro Max", StringComparison.OrdinalIgnoreCase) || p.ProductName.Contains("Ultra", StringComparison.OrdinalIgnoreCase)) score += 30;
                else if (p.ProductName.Contains("Pro", StringComparison.OrdinalIgnoreCase)) score += 20;
                if (text.Contains("camera") || text.Contains("ois") || text.Contains("tele") || text.Contains("zoom")) score += 15;
            }

            if (isGaming)
            {
                if (text.Contains("snapdragon") || text.Contains("dimensity") || text.Contains("a18") || text.Contains("a17") || text.Contains("a20")) score += 25;
                if (text.Contains("120hz") || text.Contains("gaming") || p.ProductName.Contains("Pro", StringComparison.OrdinalIgnoreCase) || p.ProductName.Contains("Ultra", StringComparison.OrdinalIgnoreCase)) score += 15;
            }

            if (isBattery)
            {
                if (text.Contains("5000") || text.Contains("5500") || text.Contains("6000") || text.Contains("mah")) score += 25;
                if (text.Contains("sạc nhanh") || p.ProductName.Contains("Plus", StringComparison.OrdinalIgnoreCase) || p.ProductName.Contains("Pro Max", StringComparison.OrdinalIgnoreCase)) score += 15;
            }

            return score;
        }

        private static string FormatRecommendationReply(
            List<ProductViewModel> topList,
            string subTypeLabel,
            bool isCamera,
            bool isGaming,
            bool isBattery,
            bool isBudget,
            decimal? minPrice,
            decimal? maxPrice)
        {
            var sb = new StringBuilder();
            string label = subTypeLabel.ToUpperInvariant();

            if (isCamera)
                sb.AppendLine($"📸 **TOP {label} CHỤP ẢNH & QUAY PHIM ĐẸP TẠI KITTYPHONE:**\n");
            else if (isGaming)
                sb.AppendLine($"🎮 **GỢI Ý {label} CHƠI GAME MƯỢT PHÙ HỢP VỚI BẠN:**\n");
            else if (isBattery)
                sb.AppendLine($"🔋 **TOP {label} PIN TRÂU, SẠC NHANH TẠI KITTYPHONE:**\n");
            else if (isBudget)
                sb.AppendLine($"💰 **CÁC MẪU {label} GIÁ TỐT, ĐÁNG MUA NHẤT:**\n");
            else
                sb.AppendLine($"📱 **KITTYBOT GỢI Ý CÁC MẪU {label} PHÙ HỢP VỚI BẠN:**\n");

            if (minPrice.HasValue && maxPrice.HasValue)
                sb.AppendLine($"*(Đã lọc trong tầm giá **{FormatPriceBadge(minPrice.Value)} – {FormatPriceBadge(maxPrice.Value)}**)*\n");
            else if (maxPrice.HasValue)
                sb.AppendLine($"*(Đã lọc tầm giá **dưới {FormatPriceBadge(maxPrice.Value)}**)*\n");
            else if (minPrice.HasValue)
                sb.AppendLine($"*(Đã lọc tầm giá **từ {FormatPriceBadge(minPrice.Value)}**)*\n");

            AppendProductItems(sb, topList);
            sb.AppendLine("\n🎯 Bạn đang ưng ý mẫu nào nhất trong số này, hoặc cần mình so sánh cụ thể không ạ?");
            return sb.ToString();
        }

        private static string FormatPriceBadge(decimal amount) =>
            amount >= 1_000_000m ? $"{amount / 1_000_000m:0.##} triệu" : $"{amount / 1_000m:0}k";

        private static void AppendProductItems(StringBuilder sb, List<ProductViewModel> items)
        {
            foreach (var p in items)
            {
                sb.AppendLine($"- **{p.ProductName}** – **{p.SellingPrice:N0}đ** (Tồn kho: {p.Quantity} máy)");
                if (!string.IsNullOrEmpty(p.OverviewDescription))
                {
                    var shortOverview = p.OverviewDescription.Length > 140
                        ? p.OverviewDescription.Substring(0, 140).Trim() + "..."
                        : p.OverviewDescription;
                    sb.AppendLine($"  → {shortOverview}");
                }
            }
        }
    }
}
