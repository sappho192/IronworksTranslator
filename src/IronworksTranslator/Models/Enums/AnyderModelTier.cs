using System.ComponentModel;

namespace IronworksTranslator.Models.Enums
{
    public enum AnyderModelTier
    {
        [Description("Anyder 1B v0.1")]
        Anyder_1B = 0,

        [Description("Anyder E2B v0.1")]
        Anyder_E2B = 1,

        [Description("Anyder E4B v0.1")]
        Anyder_E4B = 2,
    }
}
