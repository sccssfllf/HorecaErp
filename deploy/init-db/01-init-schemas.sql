-- ============================================================================
-- HoReCa ERP: Database Initialization Script
-- Schemas for decoupled services: Inventory, Orders, Audit
-- ============================================================================

CREATE SCHEMA IF NOT EXISTS inventory;
CREATE SCHEMA IF NOT EXISTS orders;
CREATE SCHEMA IF NOT EXISTS audit;

-- Grant permissions for schema usage
GRANT ALL ON SCHEMA inventory TO horeca_user;
GRANT ALL ON SCHEMA orders TO horeca_user;
GRANT ALL ON SCHEMA audit TO horeca_user;
