# Phase 10.2.2 — Identity database schema

Local SQL under `BolaDetector/database/scripts/` defines the physical schema for Database First. The directory is excluded from Git. The academic requirement prohibits committing or pushing SQL scripts, database dumps and physical database files. The existing ASP.NET Core Identity mapping stays in place. Application persistence tables are defined by separate local SQL scripts and reverse-engineered separately.

## Source and compatibility

`BolaDbContext` inherits `IdentityDbContext<IdentityUser>`, which supplies the default string-key user and role model. `AddBolaPersistence` uses Pomelo 8.0.3 and the MySQL 8.4 provider configuration, registers Identity API endpoints and EF stores, and introduces no custom Identity mapping. The repository references Identity EF 8.0.11 and EF Core Design 8.0.11. A temporary offline probe used this registration and called `Database.GenerateCreateScript()`. It observed `Stores.MaxLengthForKeys = 0`. No connection, migration, or schema creation was requested by the probe.

The Identity-only SQL keeps the provider-generated columns, keys and indexes. It omits the generated database-wide charset alteration and the unrelated `ApiProjects` table. It explicitly pins the table defaults to InnoDB, Dynamic row format and `utf8mb4_0900_ai_ci`. Since the model supplies no explicit collation, the SQL establishes that choice. Normalized name comparisons are case- and accent-insensitive under this collation. Normalized usernames and role names have unique indexes. Normalized email has a nonunique index.

The previous design proposed `utf8mb4_bin` for the future project owner key. Use the verified physical `AspNetUsers.Id` character set and collation for `projects.owner_user_id`. The proposed declaration is now `VARCHAR(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL`, with restrictive project FK delete behavior. This keeps the 12-table application design intact. Identity's own dependent rows retain cascade delete from their user or role. [MySQL foreign key rules](https://dev.mysql.com/doc/refman/8.4/en/create-table-foreign-keys.html)

## Table definitions

In the table below, columns marked **nullable** accept SQL null. All other columns are required. There are no explicit column defaults. The two claim IDs are signed `INT AUTO_INCREMENT`.

| Table | Columns and primary key | Foreign keys and secondary indexes |
| --- | --- | --- |
| `AspNetUsers` | `Id VARCHAR(255)` PK. **Nullable** `UserName`, `NormalizedUserName`, `Email`, `NormalizedEmail` are `VARCHAR(256)`. **Nullable** `PasswordHash`, `SecurityStamp`, `ConcurrencyStamp`, `PhoneNumber` are `LONGTEXT`. `EmailConfirmed`, `PhoneNumberConfirmed`, `TwoFactorEnabled`, `LockoutEnabled` are `TINYINT(1)`. `AccessFailedCount INT`. **Nullable** `LockoutEnd DATETIME(6)`. | Unique `UserNameIndex(NormalizedUserName)`. Nonunique `EmailIndex(NormalizedEmail)`. |
| `AspNetRoles` | `Id VARCHAR(255)` PK. **Nullable** `Name` and `NormalizedName` are `VARCHAR(256)`. **Nullable** `ConcurrencyStamp LONGTEXT`. | Unique `RoleNameIndex(NormalizedName)`. |
| `AspNetUserRoles` | `UserId` and `RoleId` are `VARCHAR(255)`. PK `(UserId, RoleId)`. | User and role FKs. Nonunique `IX_AspNetUserRoles_RoleId`. |
| `AspNetUserClaims` | `Id INT AUTO_INCREMENT` PK, `UserId VARCHAR(255)`, **nullable** `ClaimType` and `ClaimValue LONGTEXT`. | User FK. Nonunique `IX_AspNetUserClaims_UserId`. |
| `AspNetRoleClaims` | `Id INT AUTO_INCREMENT` PK, `RoleId VARCHAR(255)`, **nullable** `ClaimType` and `ClaimValue LONGTEXT`. | Role FK. Nonunique `IX_AspNetRoleClaims_RoleId`. |
| `AspNetUserLogins` | `LoginProvider`, `ProviderKey`, and `UserId` are `VARCHAR(255)`. **Nullable** `ProviderDisplayName LONGTEXT`. PK `(LoginProvider, ProviderKey)`. | User FK. Nonunique `IX_AspNetUserLogins_UserId`. |
| `AspNetUserTokens` | `UserId`, `LoginProvider`, and `Name` are `VARCHAR(255)`. **Nullable** `Value LONGTEXT`. PK `(UserId, LoginProvider, Name)`. | User FK, covered by the PK prefix. |

User FKs reference `AspNetUsers(Id)`, and role FKs reference `AspNetRoles(Id)`. All six use `ON DELETE CASCADE` and the default restrictive update behavior. The widest key is the token PK at up to 3,060 bytes with utf8mb4. The script targets the standard 16 KiB InnoDB page size or larger. Smaller pages can reduce the index length limit. [InnoDB limits](https://dev.mysql.com/doc/refman/8.4/en/innodb-limits.html)

## Manual MySQL Workbench procedure

1. Connect to the Docker instance on **127.0.0.1:3310** using a permitted account for schema `bola`. Use the existing credential via Workbench. The Docker internal port is 3306.
2. In that connection, select `bola` as the default schema. Use Workbench server settings and the Schemas panel to confirm the server version, an InnoDB page size of at least 16,384 bytes and an empty target schema before installation. For an existing Identity installation, proceed directly to verification. Investigate an unexpected server or partially installed schema before applying DDL.
3. Open the local `001_identity_schema.sql` using **File → Open SQL Script** and execute the whole script once on an empty schema. Inspect the Action Output for errors. DDL is applied statement by statement. If a statement fails, inspect the existing schema before attempting recovery.
4. With `bola` still selected, open and execute the local `001_identity_schema_verify.sql`. Check seven present base tables, InnoDB Dynamic, the selected charset/collation, the ordered PKs and six cascading FKs, and both unique normalized-name indexes. Check that `AspNetUsers.Id` is required `varchar(255)` with `utf8mb4_0900_ai_ci`. Refresh Schemas to see the result.

## Verification status

The scripts were prepared and checked statically against the offline provider output. They have not been executed. MySQL metadata, permissions and future project-FK integration still require verification after the manual apply.
