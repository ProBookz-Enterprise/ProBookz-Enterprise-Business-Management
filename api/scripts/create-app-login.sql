-- Makes the normal database login that the API uses. Run it once, as the PostgreSQL administrator, in the ProBookz database:
--   psql -h localhost -U postgres -d probookz -f api/scripts/create-app-login.sql
-- psql asks for the new password; it is not written in any file.
-- Why: PostgreSQL skips row-level security for a superuser, so the API must not sign in as "postgres".
\set ON_ERROR_STOP on
SELECT 'CREATE ROLE probookz_app LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE' WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'probookz_app') \gexec
\password probookz_app
GRANT USAGE ON SCHEMA public TO probookz_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO probookz_app;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO probookz_app;
-- tables of later migrations, when the same administrator runs them
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO probookz_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO probookz_app;
SELECT rolname AS login, rolsuper AS superuser, rolbypassrls AS skips_row_security FROM pg_roles WHERE rolname = 'probookz_app';
