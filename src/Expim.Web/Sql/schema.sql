-- Все деньги хранятся целым числом копеек: в SQLite нет точного десятичного типа.
CREATE TABLE IF NOT EXISTS product (
    id    INTEGER PRIMARY KEY,
    name  TEXT NOT NULL UNIQUE
);

CREATE TABLE IF NOT EXISTS marketplace (
    id    INTEGER PRIMARY KEY,
    code  TEXT NOT NULL UNIQUE,
    name  TEXT NOT NULL
);

-- Карточка товара на площадке: у одного товара разные идентификаторы на Ozon и WB.
CREATE TABLE IF NOT EXISTS listing (
    id              INTEGER PRIMARY KEY,
    product_id      INTEGER NOT NULL REFERENCES product(id),
    marketplace_id  INTEGER NOT NULL REFERENCES marketplace(id),
    external_id     TEXT NOT NULL,
    UNIQUE (marketplace_id, external_id)
);

CREATE TABLE IF NOT EXISTS receipt (
    id            INTEGER PRIMARY KEY,
    product_id    INTEGER NOT NULL REFERENCES product(id),
    receipt_date  TEXT NOT NULL,
    quantity      INTEGER NOT NULL CHECK (quantity > 0),
    unit_cost     INTEGER NOT NULL CHECK (unit_cost >= 0)
);
CREATE INDEX IF NOT EXISTS ix_receipt_product_date ON receipt(product_id, receipt_date);

CREATE TABLE IF NOT EXISTS sale (
    id          INTEGER PRIMARY KEY,
    listing_id  INTEGER NOT NULL REFERENCES listing(id),
    sale_date   TEXT NOT NULL,
    quantity    INTEGER NOT NULL CHECK (quantity > 0),
    revenue     INTEGER NOT NULL CHECK (revenue >= 0),
    -- Номер операции на площадке. У продаж, введённых вручную, пусто.
    external_id TEXT,
    UNIQUE (listing_id, external_id)  -- повторная загрузка не создаст дубль
);
CREATE INDEX IF NOT EXISTS ix_sale_date ON sale(sale_date);

CREATE TABLE IF NOT EXISTS expense (
    id       INTEGER PRIMARY KEY,
    sale_id  INTEGER NOT NULL REFERENCES sale(id),
    type     TEXT NOT NULL CHECK (type IN ('commission', 'logistics', 'ads')),
    amount   INTEGER NOT NULL  -- может быть меньше нуля: площадка иногда доплачивает продавцу
);
CREATE INDEX IF NOT EXISTS ix_expense_sale ON expense(sale_id);

-- Расчёт себестоимости по FIFO: какая партия закрыла какую продажу.
-- Производная таблица: её всегда можно удалить и рассчитать заново.
CREATE TABLE IF NOT EXISTS cost_allocation (
    sale_id     INTEGER NOT NULL REFERENCES sale(id),
    receipt_id  INTEGER NOT NULL REFERENCES receipt(id),
    quantity    INTEGER NOT NULL CHECK (quantity > 0),
    PRIMARY KEY (sale_id, receipt_id)
);
CREATE INDEX IF NOT EXISTS ix_allocation_receipt ON cost_allocation(receipt_id);
