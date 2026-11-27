import { searchProducts, getActivePromotions } from './inventoryService.js';

export async function processOfflineRuleBased(message = '') {
  const lower = message.toLowerCase();

  if (/(khuyến mãi|khuyen mai|voucher|giảm giá|ưu đãi)/.test(lower)) {
    const promos = await getActivePromotions();
    if (Array.isArray(promos) && promos.length > 0) {
      const lines = promos.slice(0, 4).map(
        (p) => `- **${p.promotion_name}** (Giảm tới **${p.discount_percent}%**)`
      );
      return {
        reply: `🎁 **KHUYẾN MÃI ĐANG CÓ TẠI KITTYPHONE:**\n\n${lines.join('\n')}`,
        toolsUsed: ['getActivePromotions'],
        engine: 'NodeJS Offline Fallback',
        tier: 2,
      };
    }
  }

  let category = 'Smartphone';
  let keyword = '';
  if (/(tai nghe|airpod)/.test(lower)) { category = 'Accessory'; keyword = 'tai nghe'; }
  else if (/(ốp|op lung)/.test(lower)) { category = 'Accessory'; keyword = 'ốp lưng'; }
  else if (/(bàn phím|keyboard)/.test(lower)) { category = 'Accessory'; keyword = 'bàn phím'; }
  else if (/(sạc|cáp)/.test(lower)) { category = 'Accessory'; keyword = 'sạc'; }
  else if (/(ipad|tablet|máy tính bảng)/.test(lower)) { category = 'Tablet'; }
  else if (/(watch|đồng hồ)/.test(lower)) { category = 'Smartwatch'; }

  const items = await searchProducts({ keyword, category });
  if (Array.isArray(items) && items.length > 0) {
    const lines = items.slice(0, 5).map(
      (p) => `- **${p.product_name}** – **${Number(p.selling_price).toLocaleString('vi-VN')}đ** (Kho: ${p.quantity} máy)`
    );
    return {
      reply: `📱 **GỢI Ý SẢN PHẨM PHÙ HỢP TẠI KITTYPHONE:**\n\n${lines.join('\n')}`,
      toolsUsed: ['searchProducts'],
      engine: 'NodeJS Offline Fallback',
      tier: 2,
    };
  }

  return {
    reply: 'Chào bạn! Mình là **KittyBot AI**. Bạn muốn tìm điện thoại, tai nghe hay phụ kiện tầm giá bao nhiêu để mình tra cứu kho ngay nhé?',
    toolsUsed: [],
    engine: 'NodeJS Offline Fallback',
    tier: 2,
  };
}
