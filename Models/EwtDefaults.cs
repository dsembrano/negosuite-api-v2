using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;

namespace negosuite_api.Models
{
    public partial class Customer
    {
        private int? defaultSalesEwtCodeId;
        public int? DefaultSalesEwtCodeId
        {
            get => defaultSalesEwtCodeId;
            set { defaultSalesEwtCodeId = value; DefaultSalesEwtCodeSpecified = true; }
        }
        [NotMapped, JsonIgnore] public bool DefaultSalesEwtCodeSpecified { get; private set; }
    }

    public partial class Config
    {
        private int? creditableWithholdingTaxReceivableAccountId;
        public int? CreditableWithholdingTaxReceivableAccountId
        {
            get => creditableWithholdingTaxReceivableAccountId;
            set { creditableWithholdingTaxReceivableAccountId = value; CwtAccountSpecified = true; }
        }
        [NotMapped, JsonIgnore] public bool CwtAccountSpecified { get; private set; }
    }
}
