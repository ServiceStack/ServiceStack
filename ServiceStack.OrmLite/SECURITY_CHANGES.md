# Security Changes & Remediation Reference (`ServiceStack.OrmLite`)

This document details security vulnerabilities identified and remediated across `ServiceStack.OrmLite`.

## 19 October 2026 — transitive Pkcs advisories and application-level mitigation

The scheduled frozen-release scan in [Actions run 38666727046](https://github.com/ServiceStack/ServiceStack/actions/runs/38666727046) detected two advisories published on 13 October in `System.Security.Cryptography.Pkcs`:

- [CVE-2026-84008 / GHSA-846f-f764-76mx](https://github.com/advisories/GHSA-846f-f764-76mx): high-severity denial of service in `SignedCms.CheckSignature`.
- [CVE-2026-70162 / GHSA-2fmv-rv2c-59x7](https://github.com/advisories/GHSA-2fmv-rv2c-59x7): moderate-severity denial of service in `EnvelopedCms.Decode` on Windows.

The archived 10.4.0 consumer baseline resolves Pkcs 8.0.1 for OrmLite.Oracle on net8.0/net10.0, and Pkcs 8.0.1/9.0.18 for OrmLite.SqlServer.Data on net8.0/net10.0 respectively. These versions match the advisories. A dependency match does not establish an exploitable path through a particular application's use of its database driver; no blanket not-affected assertion is made.

ServiceStack library packages do not introduce direct package references to override a driver's transitive dependencies. The earlier uncommitted Pkcs overrides were withdrawn. A major ServiceStack release will adopt the corrected upstream dependency after the driver updates its own requirements; this note does not claim that a provider release has already resolved these findings.

Customers can add an explicit reference in their application to the applicable patched Pkcs version (or a compatible later fixed version):

| Provider baseline | Application target framework | Application Pkcs reference |
| --- | --- | --- |
| ServiceStack.OrmLite.Oracle | net8.0, net10.0 | 8.0.2 |
| ServiceStack.OrmLite.SqlServer.Data | net8.0 | 8.0.2 |
| ServiceStack.OrmLite.SqlServer.Data | net10.0 | 9.0.21 |

Restore and inspect the application's full dependency graph, rebuild, test the actual database/application behavior and redeploy. Choose a patched version compatible with the resolved major; do not downgrade a newer fixed dependency. Follow Microsoft's runtime-update guidance separately. See the [v10.4 release notes](https://docs.servicestack.net/releases/v10_04#updating-an-affected-transitive-dependency-in-your-application) for application project examples.

The original 10.4.0 SBOMs, hashes and frozen resolutions remain unchanged. Their scheduled scan will continue to flag the original affected baseline. Record application-specific resolutions and retests separately; do not suppress these advisories or assert resolved VEX for the archived release solely because a customer application added an override.

---

## 1. SQL Injection Filter Bypass via Unclosed Quotes in `StripQuotedStrings` (`OrmLiteUtils`)
- **Severity**: High
- **Description**:
  - `isUnsafeSql` sanitizes SQL fragments before regex checking by calling `StripQuotedStrings` for single quotes `'`, double quotes `"`, and backticks `` ` ``.
  - `StripQuotedStrings` previously toggled `inQuotes = !inQuotes` upon encountering each quote delimiter. If an input fragment contained an unmatched single quote (e.g. `'; DROP TABLE Users; --`), `inQuotes` remained `true` until EOF. Everything after the initial `'` was stripped out, yielding an empty string `""` as the fragment to verify.
  - Because `""` passed `verifySql.Match()`, `isUnsafeSql` returned `false`, and `SqlVerifyFragment()` permitted the malicious injection payload to pass directly into query construction (e.g., `q.OrderBy(userInput)`).
- **Change**:
  - Updated `StripQuotedStrings` to output an `out bool inQuotes` flag and correctly account for escaped quotes (`''` and `""`).
  - Hardened `isUnsafeSql` and `SqlVerifyFragment` to treat fragments with unclosed quote delimiters as unsafe, immediately throwing an `ArgumentException`.

---

## 2. Regular Expression Denial of Service (ReDoS) in SQL Validation Regexes (`OrmLiteUtils`)
- **Severity**: Medium
- **Description**:
  - `VerifyFragmentRegEx` and `VerifySqlRegEx` used patterns with overlapping/nested repetitions `([^\\w]|^)+` without an explicit regex `matchTimeout`.
  - Malicious inputs containing repeated sequences of spaces or non-word characters could trigger catastrophic backtracking, causing thread starvation and high CPU utilization.
- **Change**:
  - Added `DefaultRegexTimeout = TimeSpan.FromSeconds(1)` to both `VerifyFragmentRegEx` and `VerifySqlRegEx`.
  - Handled `RegexMatchTimeoutException` in `isUnsafeSql` to safely fail closed (treating timed-out evaluations as unsafe).

---

## 3. Quoted Identifier Breakout in `GetQuotedName` across Dialect Providers (`OrmLiteDialectProviderBase`, `PostgreSQLDialectProvider`)
- **Severity**: Medium
- **Description**:
  - `GetQuotedName(name)` previously prepended and appended `QuoteChar` without escaping internal quote characters (e.g., `"` -> `""` in ANSI SQL / PostgreSQL / SQLite / Oracle, or `` ` `` -> `` `` `` in MySQL).
  - Any identifier containing a quote character (e.g. `table"; DROP TABLE Users; --`) could prematurely close the quoted identifier and execute arbitrary SQL.
- **Change**:
  - Hardened `GetQuotedName` in `OrmLiteDialectProviderBase` to escape embedded `QuoteChar` by doubling it.
  - Hardened `PostgreSQLDialectProvider.GetQuotedName` to quote and escape each segment individually when encountering compound identifiers (e.g. `schema.table`).

---

## 4. Unquoted / Improperly Quoted Schema Statements (`PostgreSQLDialectProvider`, `OracleOrmLiteDialectProvider`, `FirebirdOrmLiteDialectProvider`, `SqlServerOrmLiteDialectProvider`)
- **Severity**: Medium
- **Description**:
  - In `PostgreSQLDialectProvider`, `OracleOrmLiteDialectProvider`, and `FirebirdOrmLiteDialectProvider`, `ToCreateSchemaStatement` generated `CREATE SCHEMA {schemaName}` without quoting the schema name, causing syntax errors and injection vulnerabilities on schemas containing hyphens, spaces, or mixed case.
  - In `OracleOrmLiteDialectProvider` and `FirebirdOrmLiteDialectProvider`, `DoesSchemaExist` used `.Quoted()` (wrapping the schema name in double quotes `"`), which treated the schema name as an identifier column name rather than comparing against a string literal.
  - In `SqlServerOrmLiteDialectProvider`, `ToCreateSchemaStatement` used `[{schemaName}]` without escaping `]`.
- **Change**:
  - Standardized `ToCreateSchemaStatement` to quote schema identifiers using `GetQuotedName(...)` (and `]]` escaping for SQL Server bracketed identifiers).
  - Updated `DoesSchemaExist` to compare single-quoted string literals sanitized with `.SqlParam()`.

---

## 5. Unescaped Table & Column Literals in Catalog Queries (`FirebirdOrmLiteDialectProvider`, `PostgreSQLDialectProvider`)
- **Severity**: Medium
- **Description**:
  - In `FirebirdOrmLiteDialectProvider`, `DoesTableExist` interpolated `'{tableName}'` into raw SQL without `.SqlParam()` escaping.
  - In `FirebirdOrmLiteDialectProvider.ToChangeColumnNameStatement`, `QuoteTable` was erroneously invoked twice (`QuoteTable(QuoteTable(tableRef))`), producing corrupt table identifiers (`""TABLE""`).
  - In `PostgreSQLDialectProvider.ToResetSequenceStatement`, `useTable` and `useColumn` were interpolated into single-quoted string arguments in `pg_get_serial_sequence` without `.SqlParam()` escaping.
- **Change**:
  - Added `.SqlParam()` escaping to table and column literals in catalog queries across Firebird and PostgreSQL dialect providers.
  - Corrected `ToChangeColumnNameStatement` in Firebird to invoke `QuoteTable` once.

---

## 6. SavePoint Identifier Verification (`SavePoint`)
- **Severity**: Low
- **Description**:
  - Savepoint names in `SavePoint` were interpolated directly into `$"SAVEPOINT {name}"` and `$"SAVE TRANSACTION {name}"` without quotation or verification.
- **Change**:
  - Validated `name` with `SqlVerifyFragment()` upon `SavePoint` construction.

---

## 7. Base `ByteArrayConverter` Missing Hex Formatting (`ByteArrayConverter`)
- **Severity**: Low
- **Description**:
  - Base `ByteArrayConverter` did not override `ToQuotedString`, causing it to fall back to `value.ToString()` which output `'System.Byte[]'`.
- **Change**:
  - Implemented `ToQuotedString` in `ByteArrayConverter` to format byte arrays as standard hex literals (`0x...`).

---

## 8. SQL Fragment Verification Bypasses (`OrmLiteUtils`)
- **Severity**: High
- **Description**:
  - `VerifyFragmentRegEx` / `VerifySqlRegEx` only matched symbolic tokens (`--`, `;`, `/*`, `*/`, `@@`) when they were preceded by a non-word character, so fragments like `Id--`, `Id/*x*/` and `Id;TRUNCATE Users` passed `SqlVerifyFragment()`. This allowed commenting out the remainder of a query (e.g. tenant filters) or stacking statements whose keyword isn't on the deny list.
  - `StripQuotedStrings` removed quoted literals without leaving a separator, concatenating adjacent tokens so keywords were hidden, e.g. `(select'1'from Users)` was verified as `(selectfrom users)`.
  - Quoted literals were only parsed with ANSI (`''`) escaping. On MySQL (backslash escapes enabled by default) `'\''; DROP TABLE x; -- '` is a closed literal followed by injected SQL, whereas the verifier treated the entire input as one literal.
- **Change**:
  - Symbolic tokens are now illegal anywhere in a fragment (a single trailing `;` is still allowed). Removed the nested `([^\w]|^)+` repetitions from the patterns.
  - Quoted literals are replaced with a space when stripped for verification.
  - Fragments containing a backslash are verified under both ANSI and MySQL escaping semantics and must be safe under both.

---

## 9. Quoted Identifier Passthrough Bypass (`OrmLiteDialectProviderBase`)
- **Severity**: Medium
- **Description**:
  - `GetQuotedName` returned any name that started and ended with the quote character verbatim, so `"a"; DROP TABLE b; --"` bypassed embedded-quote escaping.
- **Change**:
  - Added `IsQuotedName(name, quoteChar)`, which only passes through well-formed quoted identifiers whose embedded quotes are all doubled.

---

## 10. Unescaped / Unquoted Identifiers in Oracle & Firebird (`OracleOrmLiteDialectProvider`, `FirebirdOrmLiteDialectProvider`)
- **Severity**: Medium
- **Description**:
  - Both providers override `GetQuotedName` with a private `Quote()` that emitted names **unquoted** unless `QuoteNames` was set or the name was reserved (or, in Oracle, contained a space), and never escaped embedded `"`.
- **Change**:
  - Names that aren't regular identifiers (letters, digits, `_`, `$`, `#` (Oracle) and `.`) are now always quoted, embedded `"` are doubled, and already well-formed quoted names are passed through.

---

## 11. Unescaped Format / Currency Literals (`SqliteExpression`, `MySqlExpression`, dialect `SqlDateFormat` / `SqlCurrency`)
- **Severity**: Medium
- **Description**:
  - `x => x.Date.ToString(format)` was translated into `strftime('{format}', ...)` (SQLite) and `DATE_FORMAT(..., '{format}')` (MySQL) without escaping, so a runtime `format` value could inject SQL. The base and MySQL `SqlDateFormat`, and the MySQL, SQL Server, SQLite and PostgreSQL `SqlCurrency` symbol, had the same issue.
- **Change**:
  - All are now emitted with the dialect's `GetQuotedValue()`, which also applies MySQL's backslash escaping.

---

## 12. Regression: Multi-part Schema Quoting (`QuoteSchema`, SQL Server `Sequence`)
- **Severity**: Low (correctness)
- **Description**:
  - `QuoteSchema` and SQL Server's `Sequence()` quoted multi-part schemas (e.g. `db.dbo`) by inserting `"."` and relying on `GetQuotedName` not escaping quotes. After the escaping fix in #3 this produced the single, invalid identifier `"db"".""dbo"`.
- **Change**:
  - Added `QuoteSchemaName()`, which quotes each schema part individually (`"db"."dbo"`).

---

## 13. SQL Injection from Inlined Sub Select Values (`LoadList`, `SqlExpression.WhereExists`, `MergeParamsIntoSql`)
- **Severity**: Critical ([GHSA-6r3x-rgjg-r37c](https://github.com/ServiceStack/ServiceStack/security/advisories/GHSA-6r3x-rgjg-r37c))
- **Description**:
  - `LoadSelect` (used by AutoQuery), `WhereExists` and `WhereNotExists` inlined the values of their sub selects using `MergeParamsIntoSql`, which replaced one param at a time over the whole statement. A value containing the name of another param was itself replaced, which could end its string literal and have the other value parsed as SQL.
- **Change**:
  - The reference queries of `LoadSelect` and the sub selects of `WhereExists` / `WhereNotExists` now send their values as db params.
  - `MergeParamsIntoSql` (still used to export or explain statements) replaces all params in a single pass that ignores string literals, quoted names and comments.
- **Behavior change**: `LoadReferenceSelectFilter` and overrides of `GetRefSelfSql` now see param placeholders in the SQL instead of inlined values.

---

## 14. SQL Injection in MySQL String Literals with `NO_BACKSLASH_ESCAPES` (`MySqlDialectProviderBase.GetQuotedValue`)
- **Severity**: Medium ([GHSA-6qx5-jww6-fq4m](https://github.com/ServiceStack/ServiceStack/security/advisories/GHSA-6qx5-jww6-fq4m))
- **Description**:
  - Quotes in inlined string values were escaped as `\'`. When the MySQL session's `sql_mode` includes `NO_BACKSLASH_ESCAPES` (not the default), the backslash is an ordinary character, so the quote ended the literal and the rest of the value was parsed as SQL. This affected APIs that inline values, e.g. `BulkInsert` with `BulkInsertMode.Sql`.
- **Change**:
  - Quotes are now escaped as `''`, which is a single quote in every `sql_mode`. Backslashes are still doubled, as required by the default mode.
- **Known limitation**: with `NO_BACKSLASH_ESCAPES`, backslashes in inlined values are still stored doubled. This is safe, and doesn't affect values sent as db params.
