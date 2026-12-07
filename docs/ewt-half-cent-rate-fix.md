# EWT half-cent line amounts — 7 December 2026

## Cause and correction

Web V1 calculates a line amount using `Number((quantity * rate).toFixed(2))`. Its binary floating-point result can round down at a decimal half-cent. Both APIs instead required decimal rounding away from zero. At rate 10,250.005, quantity 11 produces an exact decimal product of 112,750.055: the client submits 112,750.05 while the previous validation expected 112,750.06. Odd quantities create this midpoint; even quantities and rate 10,250.010 avoid it.

Both `Services/SalesEwtInvoices.cs` implementations now accept the adjacent lower cent only when the exact decimal product is a half-cent and the submitted line amount equals that lower cent. The existing canonical rounded amount remains valid. Discount, VAT, exempt amount and invoice-total reconciliation are still checked against the accepted line amount. There is no general one-cent tolerance. No submitted amount, rate, VAT or stored history is rewritten.

For the supplied VAT-inclusive example (11 × 10,250.005, no discount, 12% VAT, 1% EWT):

| Field | Amount |
| --- | ---: |
| Invoice total | 112,750.05 |
| EWT base | 100,669.69 |
| Expected EWT | 1,006.70 |
| Net payable | 111,743.35 |

## Verification

The new `HalfCentEwtTests` fixtures reproduce Web V1 JavaScript output for quantities 1, 2, 3, 10 and 11 at both 10,250.005 and 10,250.010. They verify EWT and net amounts, unchanged inputs, canonical rounding acceptance, and rejection of incorrect VAT, discount, header total and an extra cent reduction. The new test failed against the original V1 implementation with the reported validation error, then passed after the fix.

- V1: `dotnet run --project Tests/EwtFoundation/EwtFoundation.csproj --artifacts-path bin/ewt-half-cent-artifacts` passed the new matrix and existing foundation/Phase 2 checks, including the prior VAT-base midpoint regression. Log: `bin/ewt-half-cent-after.log`.
- V2: `dotnet test tests/Negosuite.Api.CompatibilityTests/Negosuite.Api.CompatibilityTests.csproj --artifacts-path bin/ewt-half-cent-artifacts --filter "FullyQualifiedName~HalfCentEwtTests|FullyQualifiedName~Legacy_017895"` passed 2 tests, 0 failed, 0 skipped. TRX: `bin/ewt-half-cent-results/half-cent.trx`.

These are local calculation regressions and build checks. Live browser preview, invoice posting and database persistence have not been retested for this change. No migration or client update is required for this correction. No deployment was performed. The fix adds only decimal comparisons per invoice line and no database calls; no measured performance gain is claimed.
