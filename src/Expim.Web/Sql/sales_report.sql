-- Главный отчёт: одна строка на продажу, со всеми составляющими прибыли.
-- Себестоимость и расходы сначала сворачиваются до одной строки на продажу (CTE).
-- Если соединить их напрямую, строки размножатся и суммы завысятся.
WITH cogs AS (
    SELECT a.sale_id, SUM(a.quantity * r.unit_cost) AS amount
    FROM cost_allocation a
    JOIN receipt r ON r.id = a.receipt_id
    GROUP BY a.sale_id
),
costs AS (
    SELECT sale_id,
           SUM(CASE WHEN type = 'commission' THEN amount ELSE 0 END) AS commission,
           SUM(CASE WHEN type = 'logistics'  THEN amount ELSE 0 END) AS logistics,
           SUM(CASE WHEN type = 'ads'        THEN amount ELSE 0 END) AS ads
    FROM expense
    GROUP BY sale_id
)
SELECT s.id,
       s.sale_date,
       m.name                     AS marketplace,
       p.name                     AS product,
       s.quantity,
       s.revenue,
       COALESCE(g.amount, 0)      AS cogs,
       COALESCE(c.commission, 0)  AS commission,
       COALESCE(c.logistics, 0)   AS logistics,
       COALESCE(c.ads, 0)         AS ads
FROM sale s
JOIN listing l      ON l.id = s.listing_id
JOIN product p      ON p.id = l.product_id
JOIN marketplace m  ON m.id = l.marketplace_id
LEFT JOIN cogs g    ON g.sale_id = s.id
LEFT JOIN costs c   ON c.sale_id = s.id
WHERE (@from IS NULL OR s.sale_date >= @from)
  AND (@to   IS NULL OR s.sale_date <= @to)
ORDER BY s.sale_date, s.id;
