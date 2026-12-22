-- Apex SolePOS shop server: the central PostgreSQL database and the one login the server program uses.
--
-- Run ONCE on the server computer as the PostgreSQL administrator, for example:
--   psql -U postgres -v api_password="'<type a long password>'" -f create-database.sql
--
-- * The PostgreSQL administrator (postgres) password is never put in the program's settings and never given to a
--   counter. Counters do not connect to PostgreSQL at all: they talk only to the server program (the API) over https.
-- * apex_api is not a superuser and cannot create databases or roles. It owns only the shop's database, because the
--   server program applies the program's database updates (migrations) when it starts.
-- * Nobody else may connect to the shop's database (PUBLIC is revoked).

CREATE ROLE apex_api LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS
    CONNECTION LIMIT 40
    PASSWORD :api_password;

CREATE DATABASE apexsolepos OWNER apex_api ENCODING 'UTF8' TEMPLATE template0;
REVOKE ALL ON DATABASE apexsolepos FROM PUBLIC;
GRANT CONNECT, TEMPORARY ON DATABASE apexsolepos TO apex_api;

\connect apexsolepos
ALTER SCHEMA public OWNER TO apex_api;
REVOKE ALL ON SCHEMA public FROM PUBLIC;
