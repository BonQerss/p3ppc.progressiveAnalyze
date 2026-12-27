using p3ppc.progressiveAnalyze.Template.Configuration;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

namespace p3ppc.progressiveAnalyze.Configuration;

public class Config : Configurable<Config>
{
    [Display(Order = 0)]
    [Category("General")]
    [DisplayName("Log Discoveries")]
    [Description("Writes a line to the Reloaded II log whenever an affinity is discovered, an enemy is defeated or an enemy becomes fully analyzed.")]
    [DefaultValue(true)]
    public bool LogDiscoveries { get; set; } = true;

    [Display(Order = 1)]
    [Category("General")]
    [DisplayName("Debug Logging")]
    [Description("Writes detailed analysis diagnostics to the Reloaded II log.")]
    [DefaultValue(false)]
    public bool DebugEnabled { get; set; } = false;
}

public class ConfiguratorMixin : ConfiguratorMixinBase
{
}
