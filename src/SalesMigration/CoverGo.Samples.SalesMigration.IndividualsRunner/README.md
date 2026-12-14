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

- **`fields.legacyId` is required.** It is your own key for the row, stored on the individual so
  it can be found by it afterwards, and it is what makes a re-run safe.
- **`internalCode` is never sent.** CoverGo assigns it on create.
- **Identity, contact and address types are configured per tenant.** Use the values your
  tenant defines; `passport`, `mobile` and `home` in the sample file are examples.

## Custom fields

Everything inside `.fields[]` is stored on the individual as given. The keys a tenant expects are
defined in its data schema named `client-individual`. The in-code source reads that schema and
fills one value per key it defines, so no key is hard-coded. A tenant without that schema gets
only `legacyId`.

## Re-running

Each run records which CoverGo individual every legacy id became, in a ledger file in the
working directory named after the entity and the tenant, for example
`ledger.individuals.auth.example.com_tenant.json`.

On the next run:

1. A legacy id already in the ledger is skipped.
2. The rest are looked up in CoverGo by `fields.legacyId`, 100 at a time. One match is recorded
   as existing. Several matches are reported and left alone, since creating another would add
   to the duplicates.
3. Only legacy ids CoverGo doesn't have are created.

The lookup also covers a run that stopped between a create and its ledger write, and a deleted
ledger.

A legacy id that repeats an earlier row in the same source is reported and skipped.

## Concurrency and retries

Batches of 100 rows are imported by 4 workers in parallel, each doing one lookup and then its
rows in order. The source is read only as fast as workers take batches.

Rows that fail are tried again in two more passes, after a growing delay. That includes creates
whose connection failed or timed out, which CoverGo may have completed: each pass looks the
legacy id up before creating, so a retry never duplicates. Rows CoverGo rejected for their data
fail again in every pass.

A lookup that fails stops the run, because without it the import can't tell what already exists.

The numbers come from the `Batch` section of `appsettings.json` (`BatchSize`, `MaxDegreeOfParallelism`,
`RetryPasses`, `DelayPeriod` in seconds).

## Other entities

Nothing above is specific to individuals. `BatchRunner` does the batching, the parallel workers,
the lookup before create, the retries and the ledger for any entity. An entity supplies an
`IBatchHandler<TRecord>`: its name, how to read a record's legacy id, how to find records in
CoverGo by legacy id, and how to create one. `IndividualBatchHandler` is the example; a company
import would add a `CompanyBatchHandler` over its own source and gateway, and get its own ledger file.

## What CoverGo reports

- **Validation errors** arrive inside the payload on HTTP 200, in `errors_2` with a code.
- **Some rejections**, such as a missing permission, arrive as top-level GraphQL errors instead.
- **CoverGo can create an individual and still report an error.** The individual counts as
  created, and the error is logged.

The run ends with a count of rows skipped, created, already existing and failed.
