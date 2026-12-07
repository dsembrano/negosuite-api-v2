using negosuite_api.Models;
using negosuite_api.Services;

public class HalfCentEwtTests
{
    [Xunit.Fact] public void Run()
    {
        // Web V1 toFixed(2) line amounts and unrounded VAT, captured with JavaScript.
        var rows = new[] {
            (1m,10250.005m,10250m,1098.2148m), (2m,10250.005m,20500.01m,2196.4296m),
            (3m,10250.005m,30750.01m,3294.6444m), (10m,10250.005m,102500.05m,10982.148m),
            (11m,10250.005m,112750.05m,12080.3628m), (1m,10250.010m,10250.01m,1098.2148m),
            (2m,10250.010m,20500.02m,2196.4308m), (3m,10250.010m,30750.03m,3294.6456m),
            (10m,10250.010m,102500.10m,10982.154m), (11m,10250.010m,112750.11m,12080.3688m)
        };
        var taxes = new Dictionary<int, TaxRate> { [1] = new() { Rate = 12 } };
        var code = new SalesEwtCode { Rate = 1 };
        void Check(bool value) { if (!value) throw new Exception("Half-cent EWT regression failed"); }
        void Reject(SalesInvoice invoice)
        {
            try { SalesEwtInvoices.Calculate(invoice, code, taxes); }
            catch (SalesEwtValidationException) { return; }
            throw new Exception("Incorrect half-cent invoice accepted");
        }
        foreach (var (quantity, rate, amount, vat) in rows)
        {
            var line = new SalesInvoiceDetail { Quantity=quantity, Rate=rate, Amount=amount,
                TaxRateId=1, TaxAmount=vat, DiscountAmount=0 };
            var invoice = new SalesInvoice { IsTaxExclusive=false, Amount=amount, DiscountAmount=0 };
            invoice.SalesInvoiceDetails.Add(line);
            var preview = SalesEwtInvoices.Calculate(invoice, code, taxes);
            Check(preview.Base == SalesEwtInvoices.Money(amount / 1.12m));
            Check(preview.Amount == SalesEwtInvoices.Money(preview.Base * .01m));
            Check(preview.NetAmountPayable == amount - preview.Amount);
            Check(line.Amount == amount && line.Rate == rate && line.TaxAmount == vat);
            if (quantity == 11 && rate == 10250.005m)
                Check(preview.Base == 100669.69m && preview.Amount == 1006.70m && preview.NetAmountPayable == 111743.35m);
            line.TaxAmount += .01m; Reject(invoice); line.TaxAmount = vat;
            line.DiscountAmount = 1; Reject(invoice); line.DiscountAmount = 0;
            invoice.Amount += .01m; Reject(invoice); invoice.Amount = amount;
            line.Amount = amount - .01m;
            line.TaxAmount = SalesEwtInvoices.Money(line.Amount / 1.12m) * .12m;
            invoice.Amount = line.Amount;
            Reject(invoice);
            line.Amount = SalesEwtInvoices.Money(quantity * rate);
            line.TaxAmount = SalesEwtInvoices.Money(line.Amount / 1.12m) * .12m;
            invoice.Amount = line.Amount;
            SalesEwtInvoices.Calculate(invoice, code, taxes);
        }
        Console.WriteLine("PASS half-cent EWT: 10 client fixtures, canonical rounding and tampering checks");
    }
}
