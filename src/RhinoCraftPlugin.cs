using System;
using System.Reflection;
using System.Runtime.InteropServices;
using Rhino;
using Rhino.PlugIns;

// Plug-in identity & metadata (required by Rhino 8 PlugInManager)
[assembly: AssemblyTitle("RhinoCraft")]
[assembly: AssemblyDescription("Walk, run, jump and build inside Rhino 8 - Minecraft style first/third person play mode.")]
[assembly: AssemblyConfiguration("")]
[assembly: AssemblyCompany("RhinoCraft")]
[assembly: AssemblyProduct("RhinoCraft")]
[assembly: AssemblyCopyright("Copyright © 2026 RhinoCraft")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: ComVisible(false)]
[assembly: Guid("6b1c0f3e-8a52-4d7e-9a4b-2f1e5c7d9a31")]

[assembly: PlugInDescription(DescriptionType.Address, "-")]
[assembly: PlugInDescription(DescriptionType.Country, "CN")]
[assembly: PlugInDescription(DescriptionType.Email, "dev@rhinocraft.local")]
[assembly: PlugInDescription(DescriptionType.Phone, "-")]
[assembly: PlugInDescription(DescriptionType.Fax, "-")]
[assembly: PlugInDescription(DescriptionType.Organization, "RhinoCraft")]
[assembly: PlugInDescription(DescriptionType.UpdateUrl, "")]
[assembly: PlugInDescription(DescriptionType.WebSite, "")]

namespace RhinoCraft
{
    /// <summary>
    /// RhinoCraft - play inside your Rhino model in first / third person, Minecraft style.
    /// </summary>
    public class RhinoCraftPlugin : PlugIn
    {
        public static RhinoCraftPlugin Instance { get; private set; }

        public RhinoCraftPlugin()
        {
            Instance = this;
        }

        // Load at startup so the viewport buttons are available immediately.
        public override PlugInLoadTime LoadTime => PlugInLoadTime.AtStartup;

        protected override LoadReturnCode OnLoad(ref string errorMessage)
        {
            try
            {
                GameManager.Initialize();
            }
            catch (Exception ex)
            {
                errorMessage = "RhinoCraft failed to initialize: " + ex.Message;
                return LoadReturnCode.ErrorShowDialog;
            }
            return LoadReturnCode.Success;
        }

        protected override void OnShutdown()
        {
            try { GameManager.Instance?.Shutdown(); } catch { }
            base.OnShutdown();
        }
    }
}
