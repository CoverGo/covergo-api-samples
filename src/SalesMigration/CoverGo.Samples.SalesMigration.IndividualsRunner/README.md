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

1. A legacy id already in the ledger is skipped, unless its record was reverted or a revert stopped
   while deleting it.
2. The rest are looked up, N at a time. One match is recorded as existing. Several matches are
   reported and left alone, since creating another would add to the duplicates.
3. Only legacy ids CoverGo doesn't have are created.

The lookup also covers a run that stopped between a create and its ledger write, and a deleted
ledger.

A legacy id that repeats an earlier row in the same source is reported and skipped.

## Reverting an import

Each import has a batch id: 1 for the first import in a ledger, then one more than the highest the
ledger holds. The import logs it when it starts and stores it with every ledger entry it writes. Pass
it back to undo that import, from the directory that holds the ledger:

```bash
# shows what would be deleted and what would be kept, and changes nothing
dotnet run --project src/SalesMigration/CoverGo.Samples.SalesMigration.IndividualsRunner -- --revert <batch id>

# deletes it
dotnet run --project src/SalesMigration/CoverGo.Samples.SalesMigration.IndividualsRunner -- --revert <batch id> --apply
```

**A delete can't be undone.** Importing the row again creates a new individual with a new id, and any
edits made since the import are lost.

Before you revert:

- **Make sure the import didn't overlap another one.** Two imports of individuals running at the same time
  from the same directory can get the same batch id, and reverting it deletes what both created.
- **Don't run an import of individuals at the same time.** It can record a row as existing just before the
  revert deletes it, and later imports then skip that row.
- **Check that the tenant has the claims service.** The revert looks for claims, and without the
  service every lookup fails and nothing is deleted.

Only individuals the ledger says that import created are considered, never ones it found already
existing. CoverGo deletes an individual without checking what refers to it, so the revert checks first
and keeps, with the reason logged, any individual that:

- is the main holder of a policy, or insured on one
- is the main holder of a case
- is the claimant of a claim
- is related to other records
- has a login

The revert is meant for a fresh import. It doesn't check every way a record can be used, so on an
environment already in use, check the records yourself first.

The client needs `deleteIndividuals` or `writeIndividuals`, and read access to individuals. Without
`readPolicies`, `readCases`, `readClaims` and `readLogins`, the checks above can miss something,
because CoverGo leaves out what the client may not read.

A deleted individual is marked as reverted in the ledger. Running the same revert again leaves it
alone, and the next import creates it again.

An individual the lookup doesn't return is reported as not found and stays unmarked, because CoverGo
also leaves out records your client may not read. If you know it was deleted, remove its lines from
the ledger, or the next import skips it. The exception is a record an earlier revert started to
delete without learning the outcome, for example because it was stopped: running the revert again
marks it as reverted, and the next import looks it up and creates it again if it's gone.

The program exits with code 1 if a record failed or wasn't found. Records it kept on purpose don't
count as a failure.

Some records are never reverted, because the ledger can't confirm which import created them:

- entries written before the ledger stored batch ids
- an individual CoverGo created although the call failed or timed out: the retry finds it by legacy id
  and records it as existing
- an individual whose import stopped between the create and the ledger write, which the next run
  records as existing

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
