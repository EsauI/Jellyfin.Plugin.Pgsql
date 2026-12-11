# Jellyfin.Plugin.Pgsql

Run Jellyfin 12.4 on PostgreSQL instead of SQLite, and move an existing library over from the plugin page.

[![CI](https://img.shields.io/github/actions/workflow/status/EsauI/Jellyfin.Plugin.Pgsql/ci.yml?branch=main&label=CI)](https://github.com/EsauI/Jellyfin.Plugin.Pgsql/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/EsauI/Jellyfin.Plugin.Pgsql)](https://github.com/EsauI/Jellyfin.Plugin.Pgsql/releases/latest)
[![License](https://img.shields.io/badge/license-GPL--3.0--only-blue.svg)](LICENSE)

## About

A database provider that lets Jellyfin use PostgreSQL instead of SQLite. It runs on a stock Jellyfin image and is configured entirely from the plugin page.

## Features

- **PostgreSQL provider** for Jellyfin 12.4, installed from a plugin repository like any other plugin.
- **Guided setup**: test the connection, switch Jellyfin to PostgreSQL, and switch back to SQLite from the plugin page.
- **Built-in migration from SQLite**: copies a consistent snapshot of `jellyfin.db` into PostgreSQL in a single transaction, checks the row count of every table, and only then switches Jellyfin over and restarts it.
- **Same behaviour as on SQLite**: sorting, grouping and dates follow Jellyfin's SQLite semantics, so lists, Continue Watching and filters look the same.
- **Server-side backups**: the backups Jellyfin takes before its own schema migrations are made with `CREATE DATABASE … TEMPLATE`, without `pg_dump`.
- **Password kept out of `database.xml`**: it is stored in a file only the Jellyfin user can read.

## Installation

### Requirements

- Jellyfin 12.4.
- PostgreSQL, tested with version 18.
- A direct connection from Jellyfin to PostgreSQL. Connection poolers such as PgBouncer are not supported.
- A PostgreSQL role that owns an **empty** database and has the `CREATEDB` privilege, for example:

```sql
CREATE ROLE jellyfin LOGIN PASSWORD 'change-me' CREATEDB;
CREATE DATABASE jellyfin OWNER jellyfin;
```

### Install the plugin

1. In the Jellyfin dashboard, open **Plugins** and add this plugin repository:

   ```text
   https://raw.githubusercontent.com/EsauI/Jellyfin.Plugin.Pgsql/main/manifest.json
   ```

2. Install **PostgreSQL** from the catalog.
3. Restart Jellyfin.

New versions appear in the catalog as plugin updates.

## Usage

### Migrate from SQLite

Open the plugin page (**Plugins → PostgreSQL**) while Jellyfin still runs on SQLite.

1. Enter the host, port, database, username and password.
2. Select **Test connection**. It must report that the role can create databases, owns the database, and that the database is empty.
3. Select **Migrate to PostgreSQL** and confirm.

The page shows the progress table by table. When every table is copied and verified, Jellyfin switches to PostgreSQL and restarts by itself. Reload the page after a minute: it should say *Jellyfin is using PostgreSQL*.

Changes made in Jellyfin between the snapshot and the restart, such as watch progress, are not copied, so avoid using Jellyfin during the migration. A library of about 30,000 items takes around ten seconds.

If anything fails, Jellyfin stays on SQLite and `jellyfin.db` is not modified. Fix the reported problem and run the migration again into an empty database.

### Switch back to SQLite

**Switch back to SQLite** on the plugin page points Jellyfin at `jellyfin.db` again and restarts it. That file is the database as it was at migration time: changes made while running on PostgreSQL are not copied back.

### Change the connection

**Save & restart** points Jellyfin at a PostgreSQL database that already holds Jellyfin's data, for example after moving the database to another server. It refuses an empty database, which must be filled with **Migrate to PostgreSQL** first.

## Known limitations

- **Sorting by name** follows the database's collation. With a glibc locale such as `en_US.UTF-8`, spaces and punctuation are ignored when comparing, so a few titles sort differently than on SQLite.
- **Timestamps** are stored with microsecond precision, while SQLite keeps one more digit. Some image tags change once after the migration, so clients re-download those images.
- **Session settings**: the plugin runs every connection in UTC with PostgreSQL's JIT compiler turned off, because JIT makes Jellyfin's large queries slow and memory-hungry. A different time zone or `jit = on` in the connection options is replaced, with one warning in the log.
- **Jellyfin version**: each plugin version supports one Jellyfin schema. Before upgrading Jellyfin to a new major version, wait for a plugin release that supports it.

## License

Jellyfin.Plugin.Pgsql is licensed under the GNU General Public License v3.0 only. See the [`LICENSE`](LICENSE) file for more information.
