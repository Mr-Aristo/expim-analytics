-- Партии и их остаток на конец дня @to (или на сейчас, если дата не задана).
SELECT r.id,
       r.receipt_date,
       p.name AS product,
       r.quantity,
       r.unit_cost,
       r.quantity - COALESCE(SUM(CASE WHEN s.id IS NOT NULL THEN a.quantity END), 0) AS remaining
FROM receipt r
JOIN product p               ON p.id = r.product_id
LEFT JOIN cost_allocation a  ON a.receipt_id = r.id
LEFT JOIN sale s             ON s.id = a.sale_id
                            AND (@to IS NULL OR s.sale_date <= @to)
WHERE (@to IS NULL OR r.receipt_date <= @to)
GROUP BY r.id, r.receipt_date, p.name, r.quantity, r.unit_cost
ORDER BY r.receipt_date, r.id;
