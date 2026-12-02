using System.ComponentModel;

namespace IronworksTranslator.Models.Enums
{
    public enum MiLMMTQuantization
    {
        [Description("Q4_K_M")]
        Q4_K_M = 0,

        [Description("Q8_0")]
        Q8_0,

        [Description("Q5_K_M")]
        Q5_K_M,

        [Description("Q6_K")]
        Q6_K,
    }
}
