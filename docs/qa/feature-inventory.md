# Feature inventory (QA hunt 3, on 6bffdc1)

"Chosen" is a user with `can_manage_stock` (the owner has it by nature). A person with several roles gets the union of
their tabs. Sources: `Client/MainForm.cs` (`ViewsFor`), the views, and the route tables under `Service/`.

## Menu pages by role

A = assistant, P = preparer, C = cashier, Ph = pharmacist, O = owner, S = chosen staff.

| Menu page (title) | Group | Roles |
|---|---|---|
| Dashboard | Overview | O |
| Sale (Slip) | Sales | A P C O |
| Cashier | Sales | C O |
| Dispense | Sales | Ph O |
| Customer return (Returns) | Sales | A C O |
| Bills / reprint (Bills) | Sales | C Ph O |
| Claim bills | Sales | C Ph O |
| Labels | Sales | A P Ph O |
| Customers | Sales | A C Ph O |
| Pay later accounts (Accounts) | Sales | C Ph O |
| Products (Items) | Stock | P Ph O S |
| Stock adjustment | Stock | O S |
| Stock count | Stock | P Ph O S |
| Goods received | Stock | O S |
| Purchase orders | Stock | O S |
| Reorder | Stock | P O S |
| Price update | Stock | O S |
| Suppliers | Stock | P O |
| Expiry notices (Expiring) | Stock | P Ph O |
| Prescriptions | Records | Ph O |
| Cheques and banking | Money | O |
| Attendance | Staff | everyone |
| Targets | Staff | O |
| Reports, Medicine sales, Users, Settings, Messages | Admin | O |

Window frame: Log out, menu fold, full screen, clock, shift state, connection state, shop name, backup tray alert.

## Buttons, pop-ups and workflows by page

| Page | Buttons and keys | Pop-ups and dialogs | Workflow |
|---|---|---|---|
| Login | Sign in | - | login, lock-out, session end |
| Dashboard | Take payment, Receive goods, Find an item, Day report, Refresh, tiles, lists, Show the full list | Non-moving list | day at a glance, jump to the screen |
| Sale | Add F2, search F3, Alternatives F4, Save slip F5, Hold F6, Held sales F7, Batch F8, Return F9, favourites (F10-F12, Alt+1-9), +/-, Remove, New sale Esc, Quotation, Quote list, Wholesale, customer box Ctrl+U | Wholesale buyer, Batch, Hold, Held sales (resume, discard), Quotations (reprint, convert), New customer | slip, held sale, quotation, wholesale |
| Cashier | Load slip, waiting list, Refresh F3, Cash/method tiles F4/F6/F7, card company tiles, keypad, quick cash, Save bill F5, Clear Esc, Send to terminal F8, Receipt/batch view, Return, Reprint, Bill inquiry, Cancel bill, Shift actions (open, cash in/out, summary, count cash, close) | Open shift, Cash in/out, Count cash, Close shift, Owner approval, No-shift warning, Bill inquiry, Cancel bill, LankaQR confirm | shift, slip to bill, all payment types, discounts, loyalty, pay later, terminal |
| Dispense | Load, Dispense F5, Label | confirm, label dialog | dispense |
| Customer return | Load, Return selected line, Add (no bill), Issue credit note, Clear, Find, Refund cash, Apply to account F8 | quantity, no-bill line, refund amount, confirms | returns, credit notes, refunds |
| Bills / reprint | Show, filters, Details, Reprint, Cancel bill | bill details (Print copy), cancel reason | reprint, cancel |
| Claim bills | Find bill, Make claim and print, Search, Reprint | claim print | insurance claim copy |
| Labels | templates, Print label | label dialog | dosage labels |
| Customers | Find, New F2, Edit F4, History F5, Owner settings F6, Remove data, Older bills F7 | customer form, owner settings, confirm | consent, pay later limit, tier, anonymise |
| Pay later accounts | Show, Print F6, Export F7, Take payment F5 | payment, save file | settlement, statement |
| Products | search, filters, Inactive, Previous, Next, New item, Edit, Batches, Print label | product form, batches, label | catalogue |
| Stock adjustment | Find, Save adjustment, Free replacement | batch entry | damaged, counted, free stock |
| Stock count | New count, Find, Save count, Not in the system, Review differences, Post differences, Cancel count | new count, found note, confirms | stock take (also on phone) |
| Goods received | Enter/Add/Remove line, New item, New supplier, Unlink order, Save and add to stock | line form, GRN saved form, duplicate invoice and expired batch confirms | receiving |
| Purchase orders | New order, Edit, Print, Save PDF, Mark sent, Receive, Close, Cancel | order form, confirms | ordering |
| Reorder | Refresh, Add to PO | supplier choice | suggestions |
| Price update | filters, Preview, Apply | confirm | bulk price change |
| Suppliers | New, Edit, Record payment, Export statement, Set quantity, Issue return, Print return note | supplier, payment, return confirms | payments and returns |
| Expiry notices | days, Show, band chips | - | expiring and expired |
| Prescriptions | New, Search, Open | prescription form and record | register |
| Cheques and banking | cheques, status, accounts, deposits | cheque, account, deposit | banking |
| Attendance | Show F3, Clock out F5, Correct record, Records/Day/Month | correction, confirm | hours |
| Targets | Show F5, Shop target F2, Staff target, Commission rate F4 | amount, rate | targets and commission |
| Reports | filters, 10 tabs, chart type, Export (xlsx, PDF, CSV), Show, Back up now, Cancel bill | save file | reports, day summary, backup |
| Medicine sales | filters, Refresh, Export, Export by day | save file | per medicine figures |
| Users | New user, Edit / reset PIN | user forms | accounts and roles |
| Settings | sections, Save, favourites (search, add, move, remove), printers, test prints | - | shop rules |
| Messages | New, Cancel, Try again, Refresh, Show, Print, Send to owner | new message, message detail | SMS / WhatsApp outbox |
| Phone pages `/m/` | Log in, Log out, Count tab, Dashboard tab, new count, search, Save figure, Found note, Back, Refresh | - | counting and owner view |

## Service routes (under `/api/v1` unless shown)

| Area | Routes |
|---|---|
| Health, auth | `GET /healthz` (also at root); `POST auth/login`, `auth/logout` |
| Items | `GET items`, `items/search`, `items/{id}`, `items/{id}/batches`, `items/{id}/details`, `items/{id}/alternatives`; `POST items`; `PUT items/{id}` |
| Stock | `GET/POST stock-adjustments`; `POST free-stock`; `GET/POST stock-counts`, `GET stock-counts/options`, `stock-counts/{id}`, `stock-counts/{id}/batches`; `PUT stock-counts/{id}/lines`; `POST stock-counts/{id}/post`, `/cancel` |
| Suppliers | `GET/POST suppliers`, `PATCH suppliers/{id}`; `GET supplier-accounts`, `suppliers/{id}/statement`, `/batches`, `/credit`, `/items`; `POST supplier-payments`, `supplier-returns`; `GET supplier-returns/{id}` |
| Goods and orders | `POST grns`, `grns/{id}/confirm`; `GET grns/check`; `GET/POST purchase-orders`, `GET/PUT purchase-orders/{id}`, `POST .../send`, `/cancel`, `/close`; `GET reorder-suggestions`; `GET prices/bulk-filters`; `POST prices/bulk-preview`, `bulk-apply` |
| Selling | `GET/POST slips`, `GET slips/{id}`, `POST slips/{id}/cancel`, `POST /internal/slips/expire`; `GET holds`, `POST holds/{id}/resume`, `/discard`; `GET/POST quotations`, `GET quotations/{id}`; `GET/PUT favourites` |
| Bills, returns | `GET/POST bills`, `GET bills/{id}`, `POST bills/{id}/dispense`, `/cancel`, `/reprint`; `GET/POST credit-notes`, `POST credit-notes/{id}/refunds`, `/apply-to-account` |
| Shifts | `POST shifts/open`, `shifts/{id}/close`, `shifts/{id}/cash-movements`; `GET shifts/current` |
| Customers | `GET customers/search`, `customers/{id}`, `/history`, `/statement`; `POST customers`, `customers/{id}/anonymise`, `/payments`, `/loyalty/redeem-preview`; `PUT customers/{id}` |
| Prescriptions, claims | `GET/POST prescriptions`, `GET prescriptions/{id}`; `GET/POST insurers`, `PUT insurers/{id}`; `GET/POST claims`, `GET claims/{id}`, `POST claims/{id}/print` |
| Money | `GET/POST cheques`, `POST cheques/{id}/status`; `GET/POST bank-accounts`, `bank-deposits` |
| Staff | `GET attendance`, `POST attendance/clock-out`, `PUT attendance/{id}`; `GET/PUT targets`, `GET commission`, `PUT commission/rates`; `GET/POST users`, `PATCH users/{id}` |
| Messages | `GET/POST messages`, `POST messages/{id}/cancel`, `/retry`; `GET reports/closing-message`, `POST reports/closing-message/send` |
| Reports | `GET reports/dashboard`, `daily-summary`, `cashier-summary`, `expiring-batches`, `sales`, `medicines`, `medicines/filters`, `stock`, `purchases`, `profit-loss`, `exceptions`, `non-moving`, `price-comparison` |
| Settings, backup, phone | `GET settings`, `PUT settings/{key}`, `shop`, `labels/settings`, `card-companies`; `GET backup/status`, `POST backup/run`; `GET /m`, `/m/{file}` |

## How hunt 3 ran them

- API: a whole trading day with every payment kind, discounts, loyalty, pay later, cancel, returns, refunds, cash
  movements and shift close, with every report compared to the bills (`Tests/QaHunt3Flows.cs`), on top of the
  workflow tests already in `Tests/`.
- Data entry through the screens: goods received with bonus, supplier payment, purchase order and its receipt, price
  update, split and discounted sale, part return and refund, wholesale, held sale, quotation, customer edit, pay later
  and settlement, damaged write-off, stock count, prescription, dispense, new user, shift close (`Tests/UiTests.Entry.cs`).
- Screens: each role, chosen staff and a multi-role user, on the sample data; every button and F1-F12 on every page,
  once with pop-ups cancelled and once accepted (`Tests/UiTests.Flows.cs`).
- Not reachable here: real printers, card terminal and LankaQR devices, SMS provider, rclone, a real phone browser,
  a real pulled power cord (simulated by a failing write and copied database files), Windows 7/8.1 machines.
