import express from 'express';
import { processChatMessage } from '../services/aiService.js';
import { searchProducts, getActivePromotions } from '../services/inventoryService.js';
import { executeQuery } from '../config/db.js';

const router = express.Router();

/**
 * Endpoint chính: Gửi tin nhắn đến AI Chatbot
 */
router.post('/chat', async (req, res) => {
  try {
    const { message, history, productContext } = req.body;
    if (!message || message.trim() === '') {
      return res.status(400).json({ success: false, error: 'Nội dung tin nhắn không được để trống.' });
    }

    const result = await processChatMessage(history || [], message, productContext);
    return res.json({
      success: true,
      ...result,
      timestamp: new Date().toISOString(),
    });
  } catch (error) {
    console.error('[API /chat] Lỗi:', error);
    return res.status(500).json({
      success: false,
      error: 'Đã xảy ra lỗi khi xử lý tin nhắn.',
      details: error.message,
    });
  }
});

/**
 * Endpoint kiểm tra trạng thái kết nối SQL Server & Groq API Key
 */
router.get('/health', async (req, res) => {
  const hasGroqKey = Boolean(process.env.GROQ_API_KEY && !process.env.GROQ_API_KEY.startsWith('gsk_your'));
  try {
    const rows = await executeQuery('SELECT TOP 1 product_id FROM Product');
    return res.json({
      status: 'OK',
      service: 'KittyBot NodeJS Microservice',
      database: Array.isArray(rows) ? 'Connected (Read-Only)' : 'Unknown',
      hasGroqKey,
      model: process.env.GROQ_MODEL || 'llama-3.3-70b-versatile',
    });
  } catch (error) {
    return res.json({
      status: 'DB_DISCONNECTED',
      message: error.message,
      hasGroqKey,
    });
  }
});

/**
 * Endpoint test nhanh truy vấn sản phẩm (không qua AI)
 */
router.get('/test-stock', async (req, res) => {
  try {
    const { keyword = '', category = '', brand = '', minPrice = null, maxPrice = null } = req.query;
    const data = await searchProducts({ keyword, category, brand, minPrice, maxPrice });
    const promos = await getActivePromotions();
    return res.json({ products: data, promotions: promos });
  } catch (error) {
    return res.status(500).json({ error: error.message });
  }
});

export default router;
