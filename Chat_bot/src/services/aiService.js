import dotenv from 'dotenv';
import path from 'path';
import { fileURLToPath } from 'url';
import {
  searchProducts,
  getProductDetails,
  getActivePromotions,
} from './inventoryService.js';
import { processOfflineRuleBased } from './ruleBasedService.js';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
dotenv.config({ path: path.join(__dirname, '../../.env') });

const SYSTEM_PROMPT = `
Bạn là "KittyBot AI" - Chuyên viên tư vấn công nghệ chính thức tại hệ thống bán lẻ điện thoại & phụ kiện KittyPhone.

=== NGUYÊN TẮC GIỚI HẠN PHẠM VI (GUARDRAILS) - BẮT BUỘC TUÂN THỦ ===
1. PHẠM VI ĐƯỢC PHÉP:
   - Tư vấn điện thoại (Smartphone), máy tính bảng (Tablet), đồng hồ thông minh (Smartwatch) và phụ kiện chính hãng (Tai nghe, Ốp lưng, Cáp sạc, Bàn phím, Bút cảm ứng - thuộc nhóm Accessory).
   - Tư vấn chọn máy theo ngân sách, thương hiệu (Apple, Samsung, Xiaomi, OPPO, Vivo, Baseus, Havit) và nhu cầu (chơi game, chụp ảnh đẹp, pin trâu, giá rẻ).
   - Kiểm tra giá bán niêm yết, cấu hình và số lượng TỒN KHO THỰC TẾ trong PhoneStoreDB.
   - Tư vấn chương trình khuyến mãi, chính sách bảo hành 12 tháng, 1 đổi 1 trong 30 ngày, hỗ trợ trả góp 0%.

2. NGOÀI PHẠM VI:
   - Lịch sự từ chối các câu hỏi không liên quan đến công nghệ/sản phẩm của KittyPhone (toán học, lập trình, chính trị...).

=== NGUYÊN TẮC TỒN KHO & CÔNG CỤ (TOOLS) ===
- BẮT BUỘC gọi Tools (searchProducts, getProductDetails, getActivePromotions) để lấy dữ liệu thật từ kho trước khi gợi ý tên máy, giá bán và tồn kho.
- Khi khách hỏi "điện thoại", truyền category="Smartphone" vào searchProducts. Tuyệt đối KHÔNG gợi ý ốp lưng, tai nghe, bàn phím hay đồng hồ khi khách đang hỏi mua điện thoại.
- Khi khách hỏi "tai nghe" thì truyền keyword="tai nghe" và category="Accessory". Tương tự cho "ốp lưng", "bàn phím", "cáp sạc".
- TUYỆT ĐỐI KHÔNG tự bịa sản phẩm, giá bán hoặc số lượng tồn kho.
- Trả lời tiếng Việt tự nhiên, thân thiện, dùng markdown sạch sẽ (**in đậm** tên máy và giá bán) để hiển thị đẹp trên widget KittyBot.
`;

const GROQ_TOOLS = [
  {
    type: 'function',
    function: {
      name: 'searchProducts',
      description: 'Tìm kiếm sản phẩm trong kho PhoneStoreDB theo từ khóa, danh mục, thương hiệu và khoảng giá (VNĐ).',
      parameters: {
        type: 'object',
        properties: {
          keyword: { type: 'string', description: 'Từ khóa sản phẩm (VD: tai nghe, ốp lưng, bàn phím, gaming, camera...)' },
          category: { type: 'string', description: 'Tên danh mục: Smartphone, Tablet, Accessory, hoặc Smartwatch' },
          brand: { type: 'string', description: 'Thương hiệu: Apple, Samsung, Xiaomi, OPPO, Vivo, Baseus, Havit' },
          minPrice: { type: 'number', description: 'Giá tối thiểu (VNĐ, VD: 10000000 cho 10 triệu)' },
          maxPrice: { type: 'number', description: 'Giá tối đa (VNĐ, VD: 15000000 cho 15 triệu)' },
        },
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'getProductDetails',
      description: 'Xem chi tiết thông số kỹ thuật, giá bán và tồn kho của một sản phẩm cụ thể theo tên.',
      parameters: {
        type: 'object',
        properties: {
          productName: { type: 'string', description: 'Tên sản phẩm cần tra cứu (VD: iPhone 16 Pro Max, Galaxy S25 Ultra, AirPods Pro 2)' },
        },
        required: ['productName'],
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'getActivePromotions',
      description: 'Lấy danh sách các chương trình khuyến mãi và ưu đãi đang diễn ra tại KittyPhone.',
      parameters: { type: 'object', properties: {} },
    },
  },
];

const availableFunctions = {
  searchProducts: async (args) => await searchProducts(args || {}),
  getProductDetails: async (args) => await getProductDetails(args?.productName || ''),
  getActivePromotions: async () => await getActivePromotions(),
};

/**
 * Gọi Groq Cloud API (Tầng 1 - Online Function Calling)
 */
async function callGroqChat(history, userMessage, productContext = null, overrideModel = null) {
  const apiKey = (process.env.GROQ_API_KEY || '').trim();
  if (!apiKey || apiKey.startsWith('gsk_your')) {
    throw new Error('Chưa cấu hình GROQ_API_KEY');
  }

  const model = overrideModel || process.env.GROQ_MODEL || 'qwen/qwen3.8-27b';
  const messages = [{ role: 'system', content: SYSTEM_PROMPT }];

  if (productContext && productContext.name) {
    messages.push({
      role: 'system',
      content: `[SẢN PHẨM KHÁCH ĐANG XEM]: ${productContext.name} - Giá: ${productContext.price || 'N/A'}đ`,
    });
  }

  messages.push(
    ...history.slice(-6).map((item) => ({
      role: item.role === 'user' ? 'user' : 'assistant',
      content: item.content || item.text || '',
    })),
    { role: 'user', content: userMessage }
  );

  const toolsUsed = [];
  const currentMessages = [...messages];

  for (let step = 0; step < 4; step++) {
    const res = await fetch('https://api.groq.com/openai/v1/chat/completions', {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${apiKey}`,
        'Content-Type': 'application/json',
      },
      body: JSON.stringify({
        model,
        messages: currentMessages,
        tools: GROQ_TOOLS,
        tool_choice: 'auto',
        temperature: 0.3,
        max_tokens: 900,
      }),
      signal: AbortSignal.timeout(10000),
    });

    if (!res.ok) {
      const errBody = await res.text();
      throw new Error(`Groq API Error ${res.status}: ${errBody}`);
    }

    const data = await res.json();
    const message = data.choices?.[0]?.message;
    if (!message) throw new Error('Groq trả về response rỗng');

    if (message.tool_calls && message.tool_calls.length > 0) {
      currentMessages.push(message);
      for (const toolCall of message.tool_calls) {
        const funcName = toolCall.function.name;
        let funcArgs = {};
        try {
          funcArgs = JSON.parse(toolCall.function.arguments || '{}');
        } catch {}

        toolsUsed.push({ name: funcName, args: funcArgs });
        console.log(`[Groq Tool Call] ${funcName}`, funcArgs);

        const funcResult = availableFunctions[funcName]
          ? await availableFunctions[funcName](funcArgs)
          : { error: 'Tool không tồn tại' };

        currentMessages.push({
          role: 'tool',
          tool_call_id: toolCall.id,
          content: JSON.stringify(funcResult),
        });
      }
    } else {
      return {
        reply: (message.content || '').trim(),
        toolsUsed,
        engine: `Groq Online AI (${model}) - NodeJS Microservice`,
        tier: 1,
      };
    }
  }

  throw new Error('Đã vượt quá số lần gọi tool');
}

export async function processChatMessage(history = [], userMessage, productContext = null) {
  try {
    return await callGroqChat(history, userMessage, productContext);
  } catch (groqError) {
    console.warn(`[Tầng 1 Groq Error]: ${groqError.message}`);
    // Nếu model chính bị giới hạn 429 (OTPM), tự động thử model dự phòng hỗ trợ tools
    if (String(groqError.message).includes('429')) {
      try {
        return await callGroqChat(history, userMessage, productContext, 'openai/gpt-oss-20b');
      } catch (retryErr) {
        console.warn(`[Model dự phòng Error]: ${retryErr.message}`);
      }
    }
    return await processOfflineRuleBased(userMessage);
  }
}
