-- Madara Pharmacy POS - SQLite schema
-- Money is always INTEGER cents (LKR x 100). Percent fields are basis points (2000 = 20.00%).
-- Sensitive columns are suffixed _enc and store AES-256-GCM ciphertext (BLOB, nonce||ciphertext||tag).

PRAGMA journal_mode = WAL;
PRAGMA synchronous = FULL;
PRAGMA foreign_keys = ON;
PRAGMA cache_size = -8000;

-- =========================================================================
-- R1: Users, roles, audit, settings
-- =========================================================================

CREATE TABLE users (
    id              INTEGER PRIMARY KEY,
    username        TEXT    NOT NULL UNIQUE,
    display_name    TEXT    NOT NULL,
    pin_hash        TEXT    NOT NULL,
    role            TEXT    NOT NULL CHECK (role IN ('assistant','preparer','cashier','pharmacist','owner')),
    active          INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0,1)),
    failed_attempts INTEGER NOT NULL DEFAULT 0,
    locked_until    TEXT,
    can_manage_stock INTEGER NOT NULL DEFAULT 0 CHECK (can_manage_stock IN (0,1)),  -- owner's chosen staff (v3)
    created_at      TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);
CREATE INDEX idx_users_role ON users(role);
CREATE INDEX idx_users_active ON users(active);

-- Every role a person holds (v7). users.role is the main one: 'owner' whenever the person holds owner.
CREATE TABLE IF NOT EXISTS user_roles (
    user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    role    TEXT    NOT NULL CHECK (role IN ('assistant','preparer','cashier','pharmacist','owner')),
    PRIMARY KEY (user_id, role)
);
CREATE TRIGGER IF NOT EXISTS trg_users_main_role AFTER INSERT ON users
BEGIN
    INSERT OR IGNORE INTO user_roles(user_id, role) VALUES (NEW.id, NEW.role);
END;

CREATE TABLE audit_log (
    id              INTEGER PRIMARY KEY,
    user_id         INTEGER REFERENCES users(id),
    action          TEXT    NOT NULL,
    entity_type     TEXT    NOT NULL,
    entity_id       INTEGER,
    old_json        TEXT,
    new_json        TEXT,
    ip_or_station   TEXT,
    logged_at       TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    request_id      TEXT    -- the GUID of a money request, so that a repeat is found and not recorded again
);
CREATE INDEX idx_audit_request ON audit_log(request_id) WHERE request_id IS NOT NULL;
CREATE INDEX idx_audit_user ON audit_log(user_id);
CREATE INDEX idx_audit_entity ON audit_log(entity_type, entity_id);
CREATE INDEX idx_audit_logged_at ON audit_log(logged_at);

-- Append-only enforcement
CREATE TRIGGER trg_audit_no_update BEFORE UPDATE ON audit_log
BEGIN SELECT RAISE(ABORT, 'audit_log is append-only'); END;
CREATE TRIGGER trg_audit_no_delete BEFORE DELETE ON audit_log
BEGIN SELECT RAISE(ABORT, 'audit_log is append-only'); END;

CREATE TABLE settings (
    key             TEXT    PRIMARY KEY,
    value           TEXT,
    updated_at      TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    updated_by      INTEGER REFERENCES users(id)
);
CREATE INDEX idx_settings_updated_by ON settings(updated_by);

-- =========================================================================
-- R1: Suppliers
-- =========================================================================

CREATE TABLE suppliers (
    id              INTEGER PRIMARY KEY,
    name            TEXT    NOT NULL,
    phone           TEXT,
    address         TEXT,
    rep_name        TEXT,
    rep_phone       TEXT,
    payment_terms   TEXT,
    credit_days     INTEGER NOT NULL DEFAULT 0,
    cheque_payee    TEXT,
    credit_limit_cents INTEGER NOT NULL DEFAULT 0,  -- 0 = no limit; goods received only warns (user_version 10)
    active          INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0,1)),
    created_at      TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);
CREATE INDEX idx_suppliers_name ON suppliers(name);
CREATE INDEX idx_suppliers_active ON suppliers(active);

-- =========================================================================
-- R1: Items & catalogue
-- =========================================================================

CREATE TABLE item_categories (
    id              INTEGER PRIMARY KEY,
    name            TEXT    NOT NULL,
    parent_id       INTEGER REFERENCES item_categories(id)
);
CREATE INDEX idx_item_categories_parent ON item_categories(parent_id);
CREATE INDEX idx_item_categories_name ON item_categories(name);

CREATE TABLE items (
    id                   INTEGER PRIMARY KEY,
    code                 TEXT    NOT NULL UNIQUE,
    name                 TEXT    NOT NULL,
    generic_name         TEXT,
    manufacturer         TEXT,
    rack_location        TEXT,
    pack_size            INTEGER NOT NULL DEFAULT 1 CHECK (pack_size > 0),
    unit_name            TEXT    NOT NULL DEFAULT 'unit',
    order_pack_size      INTEGER NOT NULL DEFAULT 1 CHECK (order_pack_size > 0),
    order_price_cents    INTEGER NOT NULL DEFAULT 0 CHECK (order_price_cents >= 0),
    min_stock            INTEGER NOT NULL DEFAULT 0 CHECK (min_stock >= 0),
    max_stock            INTEGER NOT NULL DEFAULT 0 CHECK (max_stock >= 0),
    expiry_notice_days   INTEGER NOT NULL DEFAULT 30 CHECK (expiry_notice_days >= 0),
    is_schedule3         INTEGER NOT NULL DEFAULT 0 CHECK (is_schedule3 IN (0,1)),
    is_preparation       INTEGER NOT NULL DEFAULT 0 CHECK (is_preparation IN (0,1)),
    is_non_returnable    INTEGER NOT NULL DEFAULT 0 CHECK (is_non_returnable IN (0,1)),
    active               INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0,1)),
    created_at           TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    updated_at           TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    mrp_per_unit         INTEGER NOT NULL DEFAULT 0     -- printed retail is per unit, not per pack (user_version 8)
);
CREATE INDEX idx_items_name ON items(name);
CREATE INDEX idx_items_generic ON items(generic_name);
CREATE INDEX idx_items_manufacturer ON items(manufacturer);
CREATE INDEX idx_items_active ON items(active);

CREATE TABLE item_barcodes (
    id              INTEGER PRIMARY KEY,
    item_id         INTEGER NOT NULL REFERENCES items(id),
    barcode         TEXT    NOT NULL UNIQUE
);
CREATE INDEX idx_item_barcodes_item ON item_barcodes(item_id);

CREATE TABLE item_prices (
    id                        INTEGER PRIMARY KEY,
    item_id                   INTEGER NOT NULL REFERENCES items(id),
    effective_from            TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    cost_cents                INTEGER NOT NULL CHECK (cost_cents >= 0),
    selling_price_cents       INTEGER NOT NULL CHECK (selling_price_cents >= 0),
    wholesale_price_cents     INTEGER NOT NULL CHECK (wholesale_price_cents >= 0),
    margin_pct                INTEGER NOT NULL DEFAULT 0,    -- basis points
    allowed_discount_pct      INTEGER NOT NULL DEFAULT 0,    -- basis points
    created_by                INTEGER REFERENCES users(id)
);
CREATE INDEX idx_item_prices_item ON item_prices(item_id);
CREATE INDEX idx_item_prices_effective ON item_prices(item_id, effective_from);
CREATE INDEX idx_item_prices_created_by ON item_prices(created_by);

CREATE TABLE item_category_map (
    item_id         INTEGER NOT NULL REFERENCES items(id),
    category_id     INTEGER NOT NULL REFERENCES item_categories(id),
    PRIMARY KEY (item_id, category_id)
);
CREATE INDEX idx_item_category_map_cat ON item_category_map(category_id);

-- =========================================================================
-- R1: GRN / Purchasing
-- =========================================================================

CREATE TABLE grns (
    id              INTEGER PRIMARY KEY,
    supplier_id     INTEGER NOT NULL REFERENCES suppliers(id),
    invoice_no      TEXT    NOT NULL,
    invoice_date    TEXT    NOT NULL,
    received_by     INTEGER NOT NULL REFERENCES users(id),
    received_at     TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    status          TEXT    NOT NULL DEFAULT 'pending' CHECK (status IN ('pending','confirmed','cancelled')),
    invoice_total_cents INTEGER,   -- supplier invoice value; NULL = what the lines add up to
    due_date        TEXT,
    invoice_gross_cents    INTEGER,                     -- as printed on the invoice
    invoice_discount_cents INTEGER,                     -- all discounts, those of the lines included
    extra_discount_cents   INTEGER NOT NULL DEFAULT 0,  -- the part that belongs to no line
    vat_cents              INTEGER NOT NULL DEFAULT 0,  -- added on top of gross less discount (user_version 8)
    cash_bill              INTEGER NOT NULL DEFAULT 0,  -- marked as a cash bill; pays nothing (user_version 8)
    pay_at_cashier         INTEGER NOT NULL DEFAULT 0   -- waits for the cashier to pay it from the drawer
);
CREATE INDEX idx_grns_supplier ON grns(supplier_id);
CREATE INDEX idx_grns_pay_at_cashier ON grns(supplier_id) WHERE pay_at_cashier=1;
CREATE INDEX idx_grns_received_by ON grns(received_by);
CREATE INDEX idx_grns_status ON grns(status);
CREATE INDEX idx_grns_invoice_no ON grns(invoice_no);

CREATE TABLE grn_lines (
    id                        INTEGER PRIMARY KEY,
    grn_id                    INTEGER NOT NULL REFERENCES grns(id),
    item_id                   INTEGER NOT NULL REFERENCES items(id),
    batch_no                  TEXT    NOT NULL,
    expiry_date               TEXT    NOT NULL,
    ordered_qty               INTEGER NOT NULL CHECK (ordered_qty >= 0),
    received_qty              INTEGER NOT NULL CHECK (received_qty >= 0),
    free_qty                  INTEGER NOT NULL DEFAULT 0 CHECK (free_qty >= 0),
    unit_cost_cents           INTEGER NOT NULL CHECK (unit_cost_cents >= 0),
    selling_price_cents       INTEGER NOT NULL CHECK (selling_price_cents >= 0),
    wholesale_price_cents     INTEGER NOT NULL CHECK (wholesale_price_cents >= 0),
    packs                     INTEGER,   -- set when the line was received in packs
    pack_size                 INTEGER,
    pack_cost_cents           INTEGER,
    discount_bps              INTEGER NOT NULL DEFAULT 0,
    line_total_cents          INTEGER,   -- what the line is charged, after its discount
    retail_price_cents        INTEGER,   -- printed retail (MRP): of one supplier pack, or of one unit
    supplier_code             TEXT,
    supplier_name             TEXT,
    retail_per_unit           INTEGER NOT NULL DEFAULT 0   -- the printed retail is per unit (user_version 8)
);
CREATE INDEX idx_grn_lines_grn ON grn_lines(grn_id);
CREATE INDEX idx_grn_lines_item ON grn_lines(item_id);

-- =========================================================================
-- R1: Batches & stock
-- =========================================================================

CREATE TABLE batches (
    id              INTEGER PRIMARY KEY,
    item_id         INTEGER NOT NULL REFERENCES items(id),
    batch_no        TEXT    NOT NULL,
    expiry_date     TEXT    NOT NULL,
    received_qty    INTEGER NOT NULL CHECK (received_qty >= 0),
    remaining_qty   INTEGER NOT NULL CHECK (remaining_qty >= 0),            -- sellable units
    damaged_qty     INTEGER NOT NULL DEFAULT 0 CHECK (damaged_qty >= 0),    -- set aside, never sold (user_version 10)
    cost_cents      INTEGER NOT NULL CHECK (cost_cents >= 0),
    supplier_id     INTEGER REFERENCES suppliers(id),
    grn_id          INTEGER REFERENCES grns(id),
    created_at      TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    free_qty        INTEGER NOT NULL DEFAULT 0 CHECK (free_qty >= 0),       -- free units taken in (user_version 16)
    damaged_free_qty INTEGER NOT NULL DEFAULT 0 CHECK (damaged_free_qty >= 0), -- free units among damaged_qty
    UNIQUE (item_id, batch_no, expiry_date)
);
CREATE INDEX idx_batches_item ON batches(item_id);
CREATE INDEX idx_batches_supplier ON batches(supplier_id);
CREATE INDEX idx_batches_grn ON batches(grn_id);
CREATE INDEX idx_batches_expiry ON batches(expiry_date);
CREATE INDEX idx_batches_item_expiry ON batches(item_id, expiry_date);
-- units going out lower the free figure (paid ones first, OQ-220); a customer return puts them back (below)
CREATE TRIGGER IF NOT EXISTS trg_batches_free_qty AFTER UPDATE OF remaining_qty ON batches
WHEN NEW.free_qty > NEW.remaining_qty
BEGIN UPDATE batches SET free_qty = NEW.remaining_qty WHERE id = NEW.id; END;

CREATE TABLE stock_reservations (
    id              INTEGER PRIMARY KEY,
    batch_id        INTEGER NOT NULL REFERENCES batches(id),
    qty             INTEGER NOT NULL CHECK (qty > 0),
    slip_id         INTEGER NOT NULL,   -- FK added after slips table
    reserved_at     TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    expires_at      TEXT    NOT NULL,
    released_at     TEXT
);
CREATE INDEX idx_stock_reservations_batch ON stock_reservations(batch_id);
CREATE INDEX idx_stock_reservations_slip ON stock_reservations(slip_id);
CREATE INDEX idx_stock_reservations_expires ON stock_reservations(expires_at) WHERE released_at IS NULL;
CREATE INDEX idx_stock_reservations_open ON stock_reservations(batch_id) WHERE released_at IS NULL;   -- (user_version 18)

-- =========================================================================
-- R1: Prescriptions
-- =========================================================================

CREATE TABLE prescriptions (
    id                   INTEGER PRIMARY KEY,
    patient_name_enc     BLOB    NOT NULL,       -- AES-256-GCM ciphertext
    patient_age          INTEGER CHECK (patient_age IS NULL OR patient_age >= 0),
    doctor_name          TEXT,
    slmc_no              TEXT,
    notes_enc            BLOB,                   -- AES-256-GCM ciphertext
    created_at           TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    created_by           INTEGER NOT NULL REFERENCES users(id),
    deleted_at           TEXT,       -- erased by the owner; the row stays for the sales that name it (user_version 17)
    deleted_by           INTEGER REFERENCES users(id)
);
CREATE INDEX idx_prescriptions_created_by ON prescriptions(created_by);
CREATE INDEX idx_prescriptions_created_at ON prescriptions(created_at);
CREATE INDEX idx_prescriptions_slmc ON prescriptions(slmc_no);

CREATE TABLE prescription_lines (
    id                   INTEGER PRIMARY KEY,
    prescription_id      INTEGER NOT NULL REFERENCES prescriptions(id),
    item_id              INTEGER NOT NULL REFERENCES items(id),
    dose                 TEXT,
    duration_days        INTEGER CHECK (duration_days IS NULL OR duration_days >= 0),
    instructions         TEXT
);
CREATE INDEX idx_prescription_lines_rx ON prescription_lines(prescription_id);
CREATE INDEX idx_prescription_lines_item ON prescription_lines(item_id);

-- =========================================================================
-- R1: Slips (basket, pre-pay)
-- =========================================================================

CREATE TABLE slips (
    id                   INTEGER PRIMARY KEY,
    slip_no              TEXT    NOT NULL UNIQUE,
    status               TEXT    NOT NULL DEFAULT 'open' CHECK (status IN ('open','paid','expired','cancelled')),
    created_by           INTEGER NOT NULL REFERENCES users(id),
    created_at           TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    expires_at           TEXT    NOT NULL,
    prescription_id      INTEGER REFERENCES prescriptions(id),
    held_name            TEXT,            -- set: a held (parked) sale, not offered for payment
    sale_type            TEXT    NOT NULL DEFAULT 'retail',   -- 'retail' or 'wholesale'
    buyer_name           TEXT             -- wholesale buyer (a business or clinic, not patient data)
);
CREATE INDEX idx_slips_status ON slips(status);
CREATE INDEX idx_slips_created_by ON slips(created_by);
CREATE INDEX idx_slips_prescription ON slips(prescription_id);
CREATE INDEX idx_slips_expires_at ON slips(expires_at) WHERE status = 'open';
CREATE INDEX idx_slips_no_nocase ON slips(slip_no COLLATE NOCASE);   -- (user_version 18)

CREATE TABLE slip_lines (
    id                   INTEGER PRIMARY KEY,
    slip_id              INTEGER NOT NULL REFERENCES slips(id),
    item_id              INTEGER NOT NULL REFERENCES items(id),
    batch_id             INTEGER NOT NULL REFERENCES batches(id),
    qty                  INTEGER NOT NULL CHECK (qty > 0),
    unit_price_cents     INTEGER NOT NULL CHECK (unit_price_cents >= 0),
    line_total_cents     INTEGER NOT NULL CHECK (line_total_cents >= 0)
);
CREATE INDEX idx_slip_lines_slip ON slip_lines(slip_id);
CREATE INDEX idx_slip_lines_item ON slip_lines(item_id);
CREATE INDEX idx_slip_lines_batch ON slip_lines(batch_id);

-- =========================================================================
-- R1: Shifts & cash movements
-- =========================================================================

CREATE TABLE shifts (
    id                        INTEGER PRIMARY KEY,
    opened_by                 INTEGER NOT NULL REFERENCES users(id),
    opened_at                 TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    closed_by                 INTEGER REFERENCES users(id),
    closed_at                 TEXT,
    opening_cash_cents        INTEGER NOT NULL CHECK (opening_cash_cents >= 0),
    expected_cash_cents       INTEGER,
    counted_cash_cents        INTEGER,
    variance_cents            INTEGER,
    notes                     TEXT
);
CREATE INDEX idx_shifts_opened_by ON shifts(opened_by);
CREATE INDEX idx_shifts_closed_by ON shifts(closed_by);
CREATE INDEX idx_shifts_opened_at ON shifts(opened_at);

CREATE TABLE cash_movements (
    id              INTEGER PRIMARY KEY,
    shift_id        INTEGER NOT NULL REFERENCES shifts(id),
    type            TEXT    NOT NULL CHECK (type IN ('paid_in','paid_out','petty','expense')),
    amount_cents    INTEGER NOT NULL CHECK (amount_cents >= 0),
    reason          TEXT    NOT NULL,
    by_user_id      INTEGER NOT NULL REFERENCES users(id),
    at              TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    -- v9: set on the paid_out of a cash refund; a note's "already refunded" is the sum of these rows.
    credit_note_id  INTEGER REFERENCES credit_notes(id),
    -- set on the opposite movement the owner records to undo a paid in / out typed by mistake
    reverses_id     INTEGER REFERENCES cash_movements(id)
);
CREATE UNIQUE INDEX idx_cash_movements_reverses ON cash_movements(reverses_id) WHERE reverses_id IS NOT NULL;
CREATE INDEX idx_cash_movements_credit_note ON cash_movements(credit_note_id);
CREATE INDEX idx_cash_movements_shift ON cash_movements(shift_id);
CREATE INDEX idx_cash_movements_user ON cash_movements(by_user_id);

-- =========================================================================
-- R1: Bills, payments, lines
-- =========================================================================

CREATE TABLE bills (
    id                   INTEGER PRIMARY KEY,
    bill_no              TEXT    NOT NULL UNIQUE,
    slip_id              INTEGER NOT NULL REFERENCES slips(id),
    shift_id             INTEGER REFERENCES shifts(id),
    type                 TEXT    NOT NULL CHECK (type IN ('normal','wholesale','proforma','quotation','holdresume')),
    status               TEXT    NOT NULL DEFAULT 'paid' CHECK (status IN ('paid','cancelled','dispensed')),
    cashier_id           INTEGER NOT NULL REFERENCES users(id),
    created_at           TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    paid_at              TEXT,
    dispensed_at         TEXT,
    pharmacist_id        INTEGER REFERENCES users(id),
    gross_cents          INTEGER NOT NULL CHECK (gross_cents >= 0),
    discount_type        TEXT    NOT NULL DEFAULT 'none' CHECK (discount_type IN ('none','pct','amount','loyalty')),
    discount_value       INTEGER NOT NULL DEFAULT 0 CHECK (discount_value >= 0),
    discount_reason      TEXT,
    net_cents            INTEGER NOT NULL CHECK (net_cents >= 0),
    paid_cents           INTEGER NOT NULL CHECK (paid_cents >= 0),
    change_cents         INTEGER NOT NULL DEFAULT 0 CHECK (change_cents >= 0),
    order_no             INTEGER,         -- 1, 2, 3... for the whole shop per local day; NULL only on bills from before shifts were required
    order_date           TEXT             -- local date (yyyy-MM-dd) order_no belongs to
);
CREATE UNIQUE INDEX idx_bills_day_order ON bills(order_date, order_no);
CREATE INDEX idx_bills_slip ON bills(slip_id);
CREATE INDEX idx_bills_shift ON bills(shift_id);
CREATE INDEX idx_bills_cashier ON bills(cashier_id);
CREATE INDEX idx_bills_pharmacist ON bills(pharmacist_id);
CREATE INDEX idx_bills_status ON bills(status);
CREATE INDEX idx_bills_created_at ON bills(created_at);
CREATE INDEX idx_bills_paid_at ON bills(paid_at);

CREATE TABLE bill_payments (
    id              INTEGER PRIMARY KEY,
    bill_id         INTEGER NOT NULL REFERENCES bills(id),
    method          TEXT    NOT NULL CHECK (method IN ('cash','card','lankaQR','transfer','wallet','voucher','cheque','credit')),
    amount_cents    INTEGER NOT NULL CHECK (amount_cents >= 0),
    reference       TEXT,
    card_last4      TEXT CHECK (card_last4 IS NULL OR length(card_last4) = 4),
    card_company    TEXT                 -- v9: card payments only, from the card_companies setting
);
CREATE INDEX idx_bill_payments_bill ON bill_payments(bill_id);
CREATE INDEX idx_bill_payments_method ON bill_payments(method);

CREATE TABLE bill_lines (
    id                        INTEGER PRIMARY KEY,
    bill_id                   INTEGER NOT NULL REFERENCES bills(id),
    slip_line_id              INTEGER REFERENCES slip_lines(id),
    item_id                   INTEGER NOT NULL REFERENCES items(id),
    batch_id                  INTEGER NOT NULL REFERENCES batches(id),
    qty                       INTEGER NOT NULL CHECK (qty > 0),
    unit_price_cents          INTEGER NOT NULL CHECK (unit_price_cents >= 0),
    line_discount_pct         INTEGER NOT NULL DEFAULT 0,    -- basis points
    line_total_cents          INTEGER NOT NULL CHECK (line_total_cents >= 0),
    free_qty                  INTEGER NOT NULL DEFAULT 0,    -- free units among qty; they cost nothing
    cost_cents                INTEGER                        -- cost of the whole line, fixed at the sale
);
-- insert the line before taking the units from the batch: paid units go first, then free ones at no cost
CREATE TRIGGER IF NOT EXISTS trg_bill_lines_cost AFTER INSERT ON bill_lines
WHEN NEW.cost_cents IS NULL
BEGIN
    UPDATE bill_lines SET free_qty = (SELECT MIN(t.free_qty, MAX(0, NEW.qty - (t.remaining_qty - t.free_qty)))
                                      FROM batches t WHERE t.id = NEW.batch_id) WHERE id = NEW.id;
    UPDATE bill_lines SET cost_cents = (qty - free_qty) * (SELECT cost_cents FROM batches WHERE id = NEW.batch_id) WHERE id = NEW.id;
END;
CREATE INDEX idx_bill_lines_bill ON bill_lines(bill_id);
CREATE INDEX idx_bill_lines_slip_line ON bill_lines(slip_line_id);
CREATE INDEX idx_bill_lines_item_bill ON bill_lines(item_id, bill_id);   -- (user_version 18)
CREATE INDEX idx_bill_lines_item ON bill_lines(item_id);
CREATE INDEX idx_bill_lines_batch ON bill_lines(batch_id);

-- =========================================================================
-- R1: Credit notes & returns
-- =========================================================================

CREATE TABLE credit_notes (
    id                   INTEGER PRIMARY KEY,
    cn_no                TEXT    NOT NULL UNIQUE,
    original_bill_id     INTEGER REFERENCES bills(id),
    reason               TEXT    NOT NULL,
    total_cents          INTEGER NOT NULL CHECK (total_cents >= 0),
    issued_by            INTEGER NOT NULL REFERENCES users(id),
    issued_at            TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    status               TEXT    NOT NULL DEFAULT 'open' CHECK (status IN ('open','redeemed','cancelled'))
);
CREATE INDEX idx_credit_notes_bill ON credit_notes(original_bill_id);
CREATE INDEX idx_credit_notes_issued_by ON credit_notes(issued_by);
CREATE INDEX idx_credit_notes_status ON credit_notes(status);

CREATE TABLE credit_note_lines (
    id                   INTEGER PRIMARY KEY,
    credit_note_id       INTEGER NOT NULL REFERENCES credit_notes(id),
    item_id              INTEGER NOT NULL REFERENCES items(id),
    batch_id             INTEGER REFERENCES batches(id),
    qty                  INTEGER NOT NULL CHECK (qty > 0),
    unit_price_cents     INTEGER NOT NULL CHECK (unit_price_cents >= 0),
    return_stock         INTEGER NOT NULL DEFAULT 0 CHECK (return_stock IN (0,1)),
    free_qty             INTEGER NOT NULL DEFAULT 0,   -- free units among qty
    cost_cents           INTEGER                       -- cost of these units as sold
);
-- the free units of a sale come back first; insert the line before putting the units back into the batch
CREATE TRIGGER IF NOT EXISTS trg_credit_note_lines_cost AFTER INSERT ON credit_note_lines
WHEN NEW.cost_cents IS NULL AND NEW.batch_id IS NOT NULL
BEGIN
    UPDATE credit_note_lines SET free_qty = (
        SELECT MIN(s.sold_free, s.prior + NEW.qty) - MIN(s.sold_free, s.prior) FROM (SELECT
            (SELECT COALESCE(SUM(l.free_qty),0) FROM bill_lines l JOIN credit_notes c ON c.original_bill_id = l.bill_id
              WHERE c.id = NEW.credit_note_id AND l.batch_id = NEW.batch_id) AS sold_free,
            (SELECT COALESCE(SUM(x.qty),0) FROM credit_note_lines x JOIN credit_notes o ON o.id = x.credit_note_id
                    JOIN credit_notes c ON c.original_bill_id = o.original_bill_id
              WHERE c.id = NEW.credit_note_id AND o.status <> 'cancelled' AND x.batch_id = NEW.batch_id AND x.id <> NEW.id) AS prior) s)
     WHERE id = NEW.id;
    UPDATE credit_note_lines SET cost_cents = (qty - free_qty) * COALESCE(
        (SELECT SUM(l.cost_cents) / NULLIF(SUM(l.qty - l.free_qty),0) FROM bill_lines l JOIN credit_notes c ON c.original_bill_id = l.bill_id
          WHERE c.id = NEW.credit_note_id AND l.batch_id = NEW.batch_id),
        (SELECT cost_cents FROM batches WHERE id = NEW.batch_id), 0) WHERE id = NEW.id;
    UPDATE batches SET free_qty = free_qty + (SELECT free_qty FROM credit_note_lines WHERE id = NEW.id)
     WHERE id = NEW.batch_id AND NEW.return_stock = 1;
END;
CREATE INDEX idx_credit_note_lines_cn ON credit_note_lines(credit_note_id);
CREATE INDEX idx_credit_note_lines_item ON credit_note_lines(item_id);
CREATE INDEX idx_credit_note_lines_batch ON credit_note_lines(batch_id);

-- =========================================================================
-- R1: Supplier returns
-- =========================================================================

CREATE TABLE supplier_returns (
    id              INTEGER PRIMARY KEY,
    sr_no           TEXT    NOT NULL UNIQUE,
    supplier_id     INTEGER NOT NULL REFERENCES suppliers(id),
    reason          TEXT    NOT NULL,
    total_cents     INTEGER NOT NULL CHECK (total_cents >= 0),
    issued_by       INTEGER NOT NULL REFERENCES users(id),
    issued_at       TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    status          TEXT    NOT NULL DEFAULT 'pending' CHECK (status IN ('pending','confirmed','cancelled')),
    note            TEXT
);
CREATE INDEX idx_supplier_returns_supplier ON supplier_returns(supplier_id);
CREATE INDEX idx_supplier_returns_issued_by ON supplier_returns(issued_by);
CREATE INDEX idx_supplier_returns_status ON supplier_returns(status);

CREATE TABLE supplier_return_lines (
    id                       INTEGER PRIMARY KEY,
    supplier_return_id       INTEGER NOT NULL REFERENCES supplier_returns(id),
    item_id                  INTEGER NOT NULL REFERENCES items(id),
    batch_id                 INTEGER NOT NULL REFERENCES batches(id),
    qty                      INTEGER NOT NULL CHECK (qty > 0),
    unit_cost_cents          INTEGER NOT NULL CHECK (unit_cost_cents >= 0),
    from_damaged             INTEGER NOT NULL DEFAULT 0,  -- taken from the damaged figure (user_version 10)
    free_qty                 INTEGER NOT NULL DEFAULT 0   -- free units among qty; they are credited at nothing
);
CREATE INDEX idx_supplier_return_lines_sr ON supplier_return_lines(supplier_return_id);
CREATE INDEX idx_supplier_return_lines_item ON supplier_return_lines(item_id);
CREATE INDEX idx_supplier_return_lines_batch ON supplier_return_lines(batch_id);

-- =========================================================================
-- Quotations: a printed price quote; no stock is reserved
CREATE TABLE quotations (
    id              INTEGER PRIMARY KEY,
    quote_no        TEXT    NOT NULL UNIQUE,
    created_by      INTEGER NOT NULL REFERENCES users(id),
    created_at      TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    valid_until     TEXT    NOT NULL,
    sale_type       TEXT    NOT NULL DEFAULT 'retail',
    buyer_name      TEXT,
    total_cents     INTEGER NOT NULL CHECK (total_cents >= 0),
    -- a removed quotation leaves the list; the row stays, so its printed number is never used again
    removed_at      TEXT,
    removed_by      INTEGER REFERENCES users(id)
);
CREATE TABLE quotation_lines (
    id               INTEGER PRIMARY KEY,
    quotation_id     INTEGER NOT NULL REFERENCES quotations(id),
    item_id          INTEGER NOT NULL REFERENCES items(id),
    qty              INTEGER NOT NULL CHECK (qty > 0),
    unit_price_cents INTEGER NOT NULL CHECK (unit_price_cents >= 0),
    line_total_cents INTEGER NOT NULL CHECK (line_total_cents >= 0)
);
CREATE INDEX idx_quotation_lines_quote ON quotation_lines(quotation_id);

-- =========================================================================
-- R1: Supplier payments (user_version 5)
-- =========================================================================

CREATE TABLE supplier_payments (
    id              INTEGER PRIMARY KEY,
    supplier_id     INTEGER NOT NULL REFERENCES suppliers(id),
    amount_cents    INTEGER NOT NULL CHECK (amount_cents > 0),
    method          TEXT    NOT NULL CHECK (method IN ('cash','cheque','transfer')),
    cheque_no       TEXT,
    cheque_date     TEXT,
    reference       TEXT,
    note            TEXT,
    paid_by         INTEGER NOT NULL REFERENCES users(id),
    paid_at         TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    payee           TEXT,
    -- set when a cashier paid it from the drawer: that shift's expected cash is lower by this payment
    shift_id        INTEGER REFERENCES shifts(id)
);
CREATE INDEX idx_supplier_payments_supplier ON supplier_payments(supplier_id);
CREATE INDEX idx_supplier_payments_shift ON supplier_payments(shift_id) WHERE shift_id IS NOT NULL;

CREATE TABLE supplier_payment_allocations (
    id              INTEGER PRIMARY KEY,
    payment_id      INTEGER NOT NULL REFERENCES supplier_payments(id),
    grn_id          INTEGER NOT NULL REFERENCES grns(id),
    amount_cents    INTEGER NOT NULL CHECK (amount_cents > 0)
);
CREATE INDEX idx_supplier_allocations_payment ON supplier_payment_allocations(payment_id);
CREATE INDEX idx_supplier_allocations_grn ON supplier_payment_allocations(grn_id);

-- the supplier's own product code and name for our item, learnt from goods received
CREATE TABLE supplier_items (
    supplier_id     INTEGER NOT NULL REFERENCES suppliers(id),
    item_id         INTEGER NOT NULL REFERENCES items(id),
    supplier_code   TEXT,
    supplier_name   TEXT,
    PRIMARY KEY (supplier_id, item_id)
);

-- =========================================================================
-- R1: Favourite keys & fridge log
-- =========================================================================

CREATE TABLE favourite_keys (
    id              INTEGER PRIMARY KEY,
    user_id         INTEGER REFERENCES users(id),    -- NULL = global
    position        INTEGER NOT NULL CHECK (position >= 0),
    item_id         INTEGER NOT NULL REFERENCES items(id),
    label           TEXT    NOT NULL,
    UNIQUE (user_id, position)
);
CREATE INDEX idx_favourite_keys_user ON favourite_keys(user_id);
CREATE INDEX idx_favourite_keys_item ON favourite_keys(item_id);

CREATE TABLE fridge_log (
    id              INTEGER PRIMARY KEY,
    logged_by       INTEGER NOT NULL REFERENCES users(id),
    logged_at       TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    temperature_c   REAL    NOT NULL,
    humidity_pct    REAL,
    notes           TEXT
);
CREATE INDEX idx_fridge_log_user ON fridge_log(logged_by);
CREATE INDEX idx_fridge_log_logged_at ON fridge_log(logged_at);

-- =========================================================================
-- R2: Customers & loyalty
-- =========================================================================

CREATE TABLE customers (
    id                   INTEGER PRIMARY KEY,
    name_enc             BLOB    NOT NULL,       -- AES-256-CBC + HMAC-SHA256 (Crypto.cs)
    phone_enc            BLOB,                   -- AES-256-CBC + HMAC-SHA256
    dob                  TEXT,                   -- not used: the date of birth is in dob_enc
    consent_history      INTEGER NOT NULL DEFAULT 0 CHECK (consent_history IN (0,1)),
    consent_refill       INTEGER NOT NULL DEFAULT 0 CHECK (consent_refill IN (0,1)),
    consent_promo        INTEGER NOT NULL DEFAULT 0 CHECK (consent_promo IN (0,1)),
    loyalty_points       INTEGER NOT NULL DEFAULT 0,
    tier                 TEXT    NOT NULL DEFAULT 'standard' CHECK (tier IN ('standard','silver','gold','preferred')),
    created_at           TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    -- user_version 11
    phone_hash           TEXT,                   -- HMAC-SHA256 of the normalised phone, for exact lookup
    dob_enc              BLOB,
    address_enc          BLOB,
    active               INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0,1)),
    credit_allowed       INTEGER NOT NULL DEFAULT 0 CHECK (credit_allowed IN (0,1)),
    credit_limit_cents   INTEGER NOT NULL DEFAULT 0 CHECK (credit_limit_cents >= 0),
    consent_history_at   TEXT,
    consent_refill_at    TEXT,
    consent_promo_at     TEXT,
    consent_by           INTEGER REFERENCES users(id),
    anonymised_at        TEXT
);
CREATE INDEX idx_customers_tier ON customers(tier);
CREATE INDEX idx_customers_created_at ON customers(created_at);

CREATE TABLE loyalty_rules (
    id              INTEGER PRIMARY KEY,
    name            TEXT    NOT NULL,
    type            TEXT    NOT NULL CHECK (type IN ('pct_discount','points_earn','points_redeem')),
    condition_json  TEXT,
    value           INTEGER NOT NULL,
    active          INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0,1)),
    valid_from      TEXT,
    valid_until     TEXT
);
CREATE INDEX idx_loyalty_rules_active ON loyalty_rules(active);
CREATE INDEX idx_loyalty_rules_type ON loyalty_rules(type);

-- =========================================================================
-- R1: Stock adjustments (user_version 3)
-- =========================================================================

CREATE TABLE stock_adjustments (
    id          INTEGER PRIMARY KEY,
    batch_id    INTEGER NOT NULL REFERENCES batches(id),
    item_id     INTEGER NOT NULL REFERENCES items(id),
    qty_before  INTEGER NOT NULL,
    qty_after   INTEGER NOT NULL CHECK (qty_after >= 0),
    qty_change  INTEGER NOT NULL,
    reason      TEXT    NOT NULL CHECK (reason IN ('counted','damaged','expired','recalled','other')),
    note        TEXT,
    adjusted_by INTEGER NOT NULL REFERENCES users(id),
    adjusted_at TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    damaged_change INTEGER NOT NULL DEFAULT 0,  -- change to batches.damaged_qty (user_version 10)
    value_cents    INTEGER,                     -- signed cost of the change; free units count nothing
    free_change    INTEGER NOT NULL DEFAULT 0   -- free units taken off (-) or put back (+) by this change
);
CREATE INDEX idx_stock_adjustments_batch ON stock_adjustments(batch_id);

-- =========================================================================
-- R2/R3 WP-B (user_version 12): purchase orders and price changes
-- =========================================================================

CREATE TABLE IF NOT EXISTS purchase_orders (
    id          INTEGER PRIMARY KEY,
    supplier_id INTEGER NOT NULL REFERENCES suppliers(id),
    status      TEXT    NOT NULL DEFAULT 'draft'
                CHECK (status IN ('draft','sent','part_received','received','cancelled','closed')),
    note        TEXT,
    created_by  INTEGER NOT NULL REFERENCES users(id),
    created_at  TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    sent_at     TEXT,
    closed_at   TEXT
);
CREATE INDEX IF NOT EXISTS idx_purchase_orders_supplier ON purchase_orders(supplier_id, status);

CREATE TABLE IF NOT EXISTS purchase_order_lines (
    id              INTEGER PRIMARY KEY,
    po_id           INTEGER NOT NULL REFERENCES purchase_orders(id),
    item_id         INTEGER NOT NULL REFERENCES items(id),
    qty             INTEGER NOT NULL CHECK (qty > 0),               -- units ordered
    pack_size       INTEGER NOT NULL DEFAULT 1 CHECK (pack_size > 0),
    unit_cost_cents INTEGER NOT NULL DEFAULT 0 CHECK (unit_cost_cents >= 0),   -- last cost, an estimate only
    received_qty    INTEGER NOT NULL DEFAULT 0 CHECK (received_qty >= 0),      -- paid units from confirmed GRNs
    UNIQUE (po_id, item_id)
);
CREATE INDEX IF NOT EXISTS idx_purchase_order_lines_item ON purchase_order_lines(item_id);

ALTER TABLE grns ADD COLUMN purchase_order_id INTEGER REFERENCES purchase_orders(id);
ALTER TABLE item_prices ADD COLUMN change_reason TEXT;   -- 'bulk' for a bulk price update

-- R2/R3 WP-C (user_version 13)
-- =========================================================================

CREATE TABLE IF NOT EXISTS bank_accounts (
    id              INTEGER PRIMARY KEY,
    bank            TEXT    NOT NULL,
    branch          TEXT,
    account_name    TEXT    NOT NULL,
    account_no      TEXT    NOT NULL,
    created_by      INTEGER NOT NULL REFERENCES users(id),
    created_at      TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    active          INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0,1)),  -- 0 = taken off the list (user_version 17)
    UNIQUE (bank, account_no)
);
CREATE TABLE IF NOT EXISTS bank_deposits (
    id              INTEGER PRIMARY KEY,
    account_id      INTEGER NOT NULL REFERENCES bank_accounts(id),
    deposit_date    TEXT    NOT NULL,
    method          TEXT    NOT NULL CHECK (method IN ('cash','cheque')),
    amount_cents    INTEGER NOT NULL CHECK (amount_cents > 0),
    slip_no         TEXT,
    note            TEXT,
    created_by      INTEGER NOT NULL REFERENCES users(id),
    created_at      TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);
CREATE INDEX IF NOT EXISTS idx_bank_deposits_account ON bank_deposits(account_id);
-- cheques given (supplier payments) and received; rows from a source are added once (UNIQUE)
CREATE TABLE IF NOT EXISTS cheques (
    id              INTEGER PRIMARY KEY,
    direction       TEXT    NOT NULL CHECK (direction IN ('given','received')),
    source_type     TEXT    NOT NULL CHECK (source_type IN ('supplier_payment','bill_payment','customer_payment','manual')),
    source_id       INTEGER,
    party_enc       BLOB,       -- manual entries only; encrypted, may name a person
    cheque_no       TEXT,
    bank            TEXT,
    due_date        TEXT,
    amount_cents    INTEGER NOT NULL CHECK (amount_cents > 0),
    status          TEXT    NOT NULL DEFAULT 'pending' CHECK (status IN ('pending','deposited','cleared','bounced','cancelled')),
    deposit_id      INTEGER REFERENCES bank_deposits(id),
    note            TEXT,
    created_by      INTEGER NOT NULL REFERENCES users(id),
    created_at      TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    deposited_on    TEXT,
    deposited_by    INTEGER REFERENCES users(id),
    closed_on       TEXT,       -- cleared, bounced (shown as "Not paid", OQ-151) or cancelled
    closed_by       INTEGER REFERENCES users(id),
    UNIQUE (source_type, source_id)
);
CREATE INDEX IF NOT EXISTS idx_cheques_status ON cheques(status, due_date);

-- R2/R3 WP-E (user_version 15): messages, attendance, commission, targets,
-- insurance claims. Kept the same as Service/Database/Upgrade15.cs.
-- =========================================================================

CREATE TABLE IF NOT EXISTS outbox_messages (
    id              INTEGER PRIMARY KEY,
    channel         TEXT    NOT NULL CHECK (channel IN ('sms','whatsapp')),
    kind            TEXT    NOT NULL CHECK (kind IN ('message','promotion','refill','closing')),
    customer_id     INTEGER REFERENCES customers(id),
    phone_enc       BLOB    NOT NULL,           -- encrypted (Crypto)
    body_enc        BLOB    NOT NULL,           -- encrypted (Crypto)
    for_date        TEXT,                       -- the day of a closing message
    status          TEXT    NOT NULL DEFAULT 'queued' CHECK (status IN ('queued','sending','sent','failed','cancelled')),
    attempts        INTEGER NOT NULL DEFAULT 0,
    last_error      TEXT,
    next_attempt_at TEXT,
    created_by      INTEGER REFERENCES users(id),
    created_at      TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    sent_at         TEXT
);
CREATE INDEX IF NOT EXISTS idx_outbox_status ON outbox_messages(status, next_attempt_at);

CREATE TABLE IF NOT EXISTS attendance (
    id                INTEGER PRIMARY KEY,
    user_id           INTEGER NOT NULL REFERENCES users(id),
    work_date         TEXT    NOT NULL,         -- shop-local yyyy-MM-dd
    clock_in          TEXT    NOT NULL,         -- UTC
    clock_out         TEXT,
    station           TEXT,
    corrected_by      INTEGER REFERENCES users(id),
    corrected_at      TEXT,
    correction_reason TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS idx_attendance_open ON attendance(user_id, work_date) WHERE clock_out IS NULL;
CREATE INDEX IF NOT EXISTS idx_attendance_date ON attendance(work_date, user_id);

CREATE TABLE IF NOT EXISTS staff_commission (
    user_id    INTEGER PRIMARY KEY REFERENCES users(id),
    rate_bps   INTEGER NOT NULL CHECK (rate_bps BETWEEN 0 AND 10000),
    updated_by INTEGER REFERENCES users(id),
    updated_at TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS sales_targets (
    month        TEXT    NOT NULL,              -- yyyy-MM
    user_id      INTEGER NOT NULL,              -- 0 = the whole shop
    amount_cents INTEGER NOT NULL CHECK (amount_cents >= 0),
    updated_by   INTEGER REFERENCES users(id),
    updated_at   TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    PRIMARY KEY (month, user_id)
);

CREATE TABLE IF NOT EXISTS insurers (
    id         INTEGER PRIMARY KEY,
    name       TEXT    NOT NULL UNIQUE COLLATE NOCASE,
    active     INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0,1)),
    created_at TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS insurance_claims (
    id            INTEGER PRIMARY KEY,
    claim_no      TEXT    NOT NULL UNIQUE,      -- CL000001
    bill_id       INTEGER NOT NULL UNIQUE REFERENCES bills(id),
    insurer_id    INTEGER REFERENCES insurers(id),  -- only on claims made before user_version 16
    member_no_enc BLOB,                             -- encrypted (Crypto); likewise
    patient_enc   BLOB    NOT NULL,             -- encrypted (Crypto)
    age_enc       BLOB,                         -- encrypted (Crypto); whole years (user_version 16)
    doctor_enc    BLOB,                         -- encrypted (Crypto)
    print_count   INTEGER NOT NULL DEFAULT 0,
    created_by    INTEGER NOT NULL REFERENCES users(id),
    created_at    TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

-- =========================================================================
-- R2/R3 WP-D (user_version 14): stock counts. Kept in step with Upgrade14.cs.
-- =========================================================================

CREATE TABLE IF NOT EXISTS stock_counts (
    id          INTEGER PRIMARY KEY,
    name        TEXT    NOT NULL,
    scope       TEXT    NOT NULL CHECK (scope IN ('all','rack','supplier')),
    rack        TEXT,
    supplier_id INTEGER REFERENCES suppliers(id),
    status      TEXT    NOT NULL DEFAULT 'open' CHECK (status IN ('open','posted','cancelled')),
    created_by  INTEGER NOT NULL REFERENCES users(id),
    created_at  TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    closed_by   INTEGER REFERENCES users(id),
    closed_at   TEXT
);

CREATE TABLE IF NOT EXISTS stock_count_lines (
    id                 INTEGER PRIMARY KEY,
    count_id           INTEGER NOT NULL REFERENCES stock_counts(id),
    batch_id           INTEGER REFERENCES batches(id),   -- NULL: found on the shelf, not in the system
    note               TEXT,
    counted_qty        INTEGER NOT NULL CHECK (counted_qty >= 0),
    expected_qty       INTEGER NOT NULL DEFAULT 0,       -- sellable units in the system when counted
    held_qty           INTEGER NOT NULL DEFAULT 0,       -- held by unpaid slips when counted
    last_adjustment_id INTEGER NOT NULL DEFAULT 0,       -- newest adjustment of the batch when counted
    counted_by         INTEGER NOT NULL REFERENCES users(id),
    counted_at         TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    applied_at         TEXT,
    adjustment_id      INTEGER REFERENCES stock_adjustments(id),
    UNIQUE (count_id, batch_id)
);

-- R2/R3 WP-A (user_version 11): the customer on slips and bills, pay later and loyalty ledgers.
-- Service/Database/Upgrade11.cs does the same for an existing database.
ALTER TABLE slips ADD COLUMN customer_id INTEGER REFERENCES customers(id);
ALTER TABLE bills ADD COLUMN customer_id INTEGER REFERENCES customers(id);
CREATE INDEX idx_bills_customer ON bills(customer_id);
CREATE INDEX idx_customers_phone_hash ON customers(phone_hash);
-- what a customer owes = SUM(amount_cents); bills are positive, everything else negative
CREATE TABLE customer_payments (
    id INTEGER PRIMARY KEY, customer_id INTEGER NOT NULL REFERENCES customers(id),
    amount_cents INTEGER NOT NULL CHECK (amount_cents > 0),
    method TEXT NOT NULL CHECK (method IN ('cash','card','cheque','transfer')),
    cheque_no TEXT, cheque_date TEXT, bank TEXT, reference TEXT,
    card_last4 TEXT CHECK (card_last4 IS NULL OR length(card_last4) = 4), card_company TEXT,
    shift_id INTEGER REFERENCES shifts(id), received_by INTEGER NOT NULL REFERENCES users(id),
    paid_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    request_id TEXT UNIQUE);
CREATE INDEX idx_customer_payments_customer ON customer_payments(customer_id);
CREATE TABLE customer_ledger (
    id INTEGER PRIMARY KEY, customer_id INTEGER NOT NULL REFERENCES customers(id),
    type TEXT NOT NULL CHECK (type IN ('bill','payment','cancel','return')),
    amount_cents INTEGER NOT NULL,
    bill_id INTEGER REFERENCES bills(id), payment_id INTEGER REFERENCES customer_payments(id),
    credit_note_id INTEGER REFERENCES credit_notes(id), by_user_id INTEGER NOT NULL REFERENCES users(id),
    at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')));
CREATE INDEX idx_customer_ledger_customer ON customer_ledger(customer_id);
CREATE INDEX idx_customer_ledger_credit_note ON customer_ledger(credit_note_id);
CREATE TABLE loyalty_ledger (
    id INTEGER PRIMARY KEY, customer_id INTEGER NOT NULL REFERENCES customers(id),
    type TEXT NOT NULL CHECK (type IN ('earn','redeem','earn_reversal','redeem_reversal')),
    points INTEGER NOT NULL,
    bill_id INTEGER REFERENCES bills(id), credit_note_id INTEGER REFERENCES credit_notes(id),
    by_user_id INTEGER NOT NULL REFERENCES users(id),
    at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')));
CREATE INDEX idx_loyalty_ledger_customer ON loyalty_ledger(customer_id);
CREATE INDEX idx_loyalty_ledger_bill ON loyalty_ledger(bill_id);

-- =========================================================================
-- R2/R3 owner answers (user_version 16): free replacement units received
-- without an invoice. Kept the same as Service/Database/Upgrade16.cs.
-- =========================================================================

CREATE TABLE IF NOT EXISTS free_receipts (
    id                INTEGER PRIMARY KEY,
    item_id           INTEGER NOT NULL REFERENCES items(id),
    batch_id          INTEGER NOT NULL REFERENCES batches(id),
    supplier_id       INTEGER NOT NULL REFERENCES suppliers(id),
    rep_name          TEXT,
    qty               INTEGER NOT NULL CHECK (qty > 0),
    replaces_batch_id INTEGER REFERENCES batches(id),   -- the expired batch these replace
    note              TEXT,
    received_by       INTEGER NOT NULL REFERENCES users(id),
    received_at       TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);
CREATE INDEX IF NOT EXISTS idx_free_receipts_batch ON free_receipts(batch_id);

-- user_version 17: money entered by mistake is undone by a row here; the original is never changed or erased.
-- Kept the same as Service/Database/Upgrade17.cs.
CREATE TABLE IF NOT EXISTS reversals (
    id          INTEGER PRIMARY KEY,
    kind        TEXT    NOT NULL CHECK (kind IN ('supplier_payment','customer_payment','bank_deposit','cheque')),
    source_id   INTEGER NOT NULL,
    reason      TEXT    NOT NULL,
    reversed_by INTEGER NOT NULL REFERENCES users(id),
    reversed_at TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    UNIQUE (kind, source_id)
);

-- set only by the Remove button, so a customer return can tell a removed product from one switched off for sale.
-- Kept the same as Service/Database/Removals.cs.
ALTER TABLE items ADD COLUMN removed_at TEXT;
