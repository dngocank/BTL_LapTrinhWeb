import { executeQuery } from '../config/db.js';

function isLikelyMojibake(text = '') {
  return text.includes('Ă') || text.includes('á»') || text.includes('Ä') || text.includes('Ã');
}

function deduplicateProducts(rows = []) {
  const map = new Map();
  for (const row of rows) {
    const key = (row.product_name || '')
      .normalize('NFD')
      .replace(/[\u0300-\u036f]/g, '')
      .replace(/[^a-zA-Z0-9]/g, '')
      .toLowerCase();
    const existing = map.get(key);
    if (!existing || (isLikelyMojibake(existing.product_name) && !isLikelyMojibake(row.product_name))) {
      map.set(key, row);
    }
  }
  return Array.from(map.values());
}

/**
 * 1. Tìm kiếm sản phẩm trong PhoneStoreDB theo từ khóa, danh mục, hãng và khoảng giá.
 *    (Chỉ SELECT các cột công khai, KHÔNG SELECT import_price).
 */
export async function searchProducts({ keyword = '', category = '', brand = '', minPrice = null, maxPrice = null } = {}) {
  try {
    let query = `
      SELECT TOP 20
        p.product_id,
        p.product_name,
        b.brand_name,
        c.category_name,
        p.selling_price,
        p.quantity,
        CASE
          WHEN p.quantity = 0 THEN N'Tạm hết hàng'
          WHEN p.quantity <= 5 THEN N'Sắp hết hàng'
          ELSE N'Còn hàng'
        END AS stock_status,
        LEFT(ISNULL(p.description, N''), 280) AS short_description
      FROM Product p
      INNER JOIN Brand b ON p.brand_id = b.brand_id
      INNER JOIN Category c ON p.category_id = c.category_id
      WHERE p.is_active = 1
    `;

    const inputs = {};

    if (keyword && keyword.trim() !== '') {
      inputs.keyword = `%${keyword.trim()}%`;
      query += ` AND (p.product_name LIKE @keyword OR p.description LIKE @keyword OR b.brand_name LIKE @keyword OR c.category_name LIKE @keyword)`;
    }

    if (category && category.trim() !== '') {
      inputs.category = `%${category.trim()}%`;
      query += ` AND c.category_name LIKE @category`;
    }

    if (brand && brand.trim() !== '') {
      inputs.brand = `%${brand.trim()}%`;
      query += ` AND (b.brand_name LIKE @brand OR p.product_name LIKE @brand)`;
    }

    if (minPrice !== null && minPrice !== undefined && !Number.isNaN(Number(minPrice))) {
      inputs.minPrice = Number(minPrice);
      query += ` AND p.selling_price >= @minPrice`;
    }

    if (maxPrice !== null && maxPrice !== undefined && !Number.isNaN(Number(maxPrice))) {
      inputs.maxPrice = Number(maxPrice);
      query += ` AND p.selling_price <= @maxPrice`;
    }

    query += ` ORDER BY p.selling_price DESC`;

    const rows = await executeQuery(query, inputs);
    return deduplicateProducts(rows).slice(0, 10);
  } catch (error) {
    console.error('[InventoryService] Lỗi searchProducts:', error.message);
    return { error: 'Không thể truy vấn CSDL: ' + error.message };
  }
}

/**
 * 2. Lấy chi tiết cấu hình & tồn kho của sản phẩm theo tên
 */
export async function getProductDetails(productName = '') {
  try {
    const query = `
      SELECT TOP 6
        p.product_id,
        p.product_name,
        b.brand_name,
        c.category_name,
        p.selling_price,
        p.quantity,
        CASE WHEN p.quantity > 0 THEN N'Còn hàng' ELSE N'Tạm hết hàng' END AS stock_status,
        p.description
      FROM Product p
      INNER JOIN Brand b ON p.brand_id = b.brand_id
      INNER JOIN Category c ON p.category_id = c.category_id
      WHERE p.is_active = 1
        AND p.product_name LIKE @keyword
      ORDER BY p.selling_price DESC
    `;
    const rows = await executeQuery(query, { keyword: `%${productName.trim()}%` });
    return deduplicateProducts(rows).slice(0, 3);
  } catch (error) {
    console.error('[InventoryService] Lỗi getProductDetails:', error.message);
    return { error: 'Không thể truy vấn chi tiết sản phẩm: ' + error.message };
  }
}

/**
 * 3. Lấy danh sách chương trình khuyến mãi đang hoạt động
 */
export async function getActivePromotions() {
  try {
    const query = `
      SELECT
        promotion_name,
        discount_percent,
        start_date,
        end_date,
        description
      FROM Promotion
      WHERE is_active = 1
        AND end_date >= CAST(GETDATE() AS DATE)
      ORDER BY discount_percent DESC
    `;
    const rows = await executeQuery(query);
    return rows;
  } catch (error) {
    console.error('[InventoryService] Lỗi getActivePromotions:', error.message);
    return { error: 'Lỗi lấy khuyến mãi: ' + error.message };
  }
}
