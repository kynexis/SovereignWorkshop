namespace SovereignWorkshop.Core.Configuration
{
    public class LlmSettings
    {
        public bool UseLocalLlm { get; set; }
        
        // when true, client/system instructions are sent to model as "developer" role
        public bool UseDeveloperRole { get; set; } = false;
    }
}
