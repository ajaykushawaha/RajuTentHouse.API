# RajuTentHouse.API
See `../README.md` for setup, database migration, seed administrator configuration and API routes.

Before running, configure `Jwt:Key` and `SeedAdmin:Email` / `SeedAdmin:Password` using .NET user-secrets or environment variables. Do not commit secrets.

### Customers API

- `GET /api/customers?search=&page=1&pageSize=10` — permission `Customers.View`; SQL-side search by name, phone, email, address and normalized phone, plus server-side pagination.
- `GET /api/customers/{id}` — permission `Customers.View`.
- `POST /api/customers` — permission `Customers.Create`; validates input and rejects duplicate normalized phone numbers.
- `PUT /api/customers/{id}` — permission `Customers.Update`; validates input and rejects duplicate normalized phone numbers excluding the current customer.
- `DELETE /api/customers/{id}` — permission `Customers.Delete`; permanently deletes the contact row after frontend confirmation and writes a retained audit event.

Run `database/upgrade-customer-management.sql` after backing up the database. Customer mutations are recorded in `SecurityEvents` and can be reviewed at `/api/security/audit-events` by a user with `Audit.View`. Never rely on the React permission checks alone; the API enforces permissions independently.
