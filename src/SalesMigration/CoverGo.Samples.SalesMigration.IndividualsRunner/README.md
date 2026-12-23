# Individuals sample

Creates individuals (members and clients) in a CoverGo tenant through `createIndividual` on the
V1 gateway in an idempotent manner.

## Run it

```bash
# reads individuals.sample.json
dotnet run --project src/SalesMigration/CoverGo.Samples.SalesMigration.IndividualsRunner

# reads your own extract
dotnet run --project src/SalesMigration/CoverGo.Samples.SalesMigration.IndividualsRunner -- --source path/to/extract.json

# builds one individual in code, no file involved
dotnet run --project src/SalesMigration/CoverGo.Samples.SalesMigration.IndividualsRunner -- --in-code
```

Settings come from `appsettings.json`, overridden by the environment.

## Supplying your data

Implement `IIndividualSource` over your own store and register it in place of the two reference
sources. Each row becomes an `Individual`; `individuals.sample.json` shows the shape.

- **A legacy id is required.** It is your own key for the row, stored inside `.fields[]` so the
  individual can be found by it afterwards, and it is what makes a re-run safe. It sits at
  `fields.legacyId` unless `Individuals:LegacyIdField` says otherwise: a key, or a dotted path such
  as `legacy.id` for `{ "legacy": { "id": "…" } }`. Set it before the first run and never change
  it, because individuals already created are only found under the path they were created with.
  The legacy id must be a JSON string, such as `"123"` rather than `123`. CoverGo never matches a
  string against a stored number, so a numeric id couldn't be found again; such a row fails as
  having no legacy id.
- **`internalCode` is never sent.** CoverGo assigns it on create.
- **Identity, contact and address types are configured per tenant.** Use the values your
  tenant defines; `passport`, `mobile` and `home` in the sample file are examples.

## Custom fields

Everything inside `.fields[]` is stored on the individual as given. The keys a tenant expects are
defined in its data schema named `client-individual`. The in-code source reads that schema and
fills one value per key it defines, so no key is hard-coded. A tenant without that schema gets
only the legacy id.

## Re-running

Each run records which CoverGo individual every legacy id became, in a ledger file named after
the entity and the tenant, for example `ledger.individuals.auth.example.com_tenant.json`. It is
written to the directory the run starts in, not next to the program: with the commands above,
that is the repository root. Run from the same directory every time, or the next run won't find
the ledger and looks every legacy id up again. `.gitignore` excludes `ledger.*.json`, since the
file names your tenant and holds your legacy ids.

On the next run:

1. A legacy id already in the ledger is skipped.
2. The rest are looked up, N at a time. One match is recorded as existing. Several matches are
   reported and left alone, since creating another would add to the duplicates.
3. Only legacy ids CoverGo doesn't have are created.

The lookup also covers a run that stopped between a create and its ledger write, and a deleted
ledger.

A legacy id that repeats an earlier row in the same source is reported and skipped.

## Concurrency and retries

Batches of N rows are imported by N workers in parallel, each doing one lookup and then its
rows in order. The source is read only as fast as workers take batches.

Each lookup and each row is retried on its own, up to `Batch:RetryAttempts` times. The delay
starts at `Batch:DelayPeriod` seconds and roughly doubles with each retry, with random jitter so
parallel workers don't all retry at the same moment. A row is retried when its create failed,
including a create whose connection failed or timed out, which CoverGo may have completed: each
retry looks the legacy id up again before creating, so it never duplicates. Rows CoverGo rejected
for their data fail on every attempt.

A failure that outlasts its retries doesn't stop the run. A lookup that still fails fails its
whole batch, since without it the import can't tell which of those rows already exist; a row that
still fails, or whose ledger write fails, fails alone. Each failure is logged with its exception
and counted as failed, and the next run picks those rows up again.

## What CoverGo reports

- **Validation errors** arrive inside the payload on HTTP 200, in `errors_2` with a code.
- **Some rejections**, such as a missing permission, arrive as top-level GraphQL errors instead.
- **CoverGo can create an individual and still report an error.** The individual counts as
  created, and the error is logged.

The run ends with a count of rows skipped, created, already existing and failed.
