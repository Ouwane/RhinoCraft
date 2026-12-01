using System;
using System.Drawing;
using System.IO;
using System.Text;
using Rhino;
using Rhino.Display;

namespace RhinoCraft
{
    /// <summary>
    /// Locates the user's existing "SunLite SketchUp" display mode in Rhino 8,
    /// or automatically creates an identical "SunLite SketchUp" mode (based on Shaded,
    /// CastShadows=Off, SketchUp crisp black edges & matte shading) if not yet installed.
    /// </summary>
    internal static class SunLiteDisplayMode
    {
        public static readonly Guid SunLiteSketchUpId = new Guid("d6c7f38a-5d72-4a86-bf8e-3f0a81fe0011");
        public const string ModeName = "SunLite SketchUp";

        public static DisplayModeDescription EnsureAndGet()
        {
            // 1. Check by exact SunLite SketchUp GUID first
            var byId = DisplayModeDescription.GetDisplayMode(SunLiteSketchUpId);
            if (byId != null) return byId;

            // 2. Check by EnglishName or LocalName (case-insensitive, e.g. "sunlite sketchup")
            var allModes = DisplayModeDescription.GetDisplayModes();
            if (allModes != null)
            {
                foreach (var m in allModes)
                {
                    if (m == null) continue;
                    if (string.Equals(m.EnglishName, ModeName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(m.LocalName, ModeName, StringComparison.OrdinalIgnoreCase))
                    {
                        return m;
                    }
                }
            }

            // 3. Not found on this machine -> Import the built-in SunLite SketchUp .ini definition!
            string tempIni = Path.Combine(Path.GetTempPath(), "RhinoCraft_SunLiteSketchUp_" + Guid.NewGuid().ToString("N") + ".ini");
            try
            {
                File.WriteAllText(tempIni, BuiltInSunLiteSketchUpIni, Encoding.UTF8);
                Guid importedId = DisplayModeDescription.ImportFromFile(tempIni);
                if (importedId != Guid.Empty)
                {
                    var imported = DisplayModeDescription.GetDisplayMode(importedId);
                    if (imported != null)
                    {
                        RhinoApp.WriteLine("[RhinoCraft] 已自动新建 'SunLite SketchUp' 轻量显示模式。");
                        return imported;
                    }
                }
            }
            catch { }
            finally
            {
                try { if (File.Exists(tempIni)) File.Delete(tempIni); } catch { }
            }

            // 4. Fallback: Programmatically clone Shaded mode and apply SketchUp-style attributes
            try
            {
                Guid copyId = DisplayModeDescription.CopyDisplayMode(DisplayModeDescription.ShadedId, ModeName);
                if (copyId != Guid.Empty)
                {
                    var dm = DisplayModeDescription.GetDisplayMode(copyId);
                    if (dm != null)
                    {
                        var attr = dm.DisplayAttributes;
                        attr.ShadingEnabled = true;
                        attr.CastShadows = false;
                        attr.ShadowsOn = false;
                        attr.AmbientLightingColor = Color.FromArgb(102, 102, 102);
                        attr.ShowIsoCurves = false;
                        attr.ShowSurfaceEdges = true;
                        attr.SurfaceEdgeThickness = 1;
                        attr.ShowMeshEdges = false;
                        attr.SetFill(
                            Color.FromArgb(75, 158, 235),
                            Color.FromArgb(36, 66, 84),
                            Color.FromArgb(200, 200, 200),
                            Color.FromArgb(140, 140, 140));
                        DisplayModeDescription.UpdateDisplayMode(dm);
                        return DisplayModeDescription.GetDisplayMode(copyId) ?? dm;
                    }
                }
            }
            catch { }

            return DisplayModeDescription.GetDisplayMode(DisplayModeDescription.ShadedId);
        }

        private const string BuiltInSunLiteSketchUpIni = @"[DisplayMode\d6c7f38a-5d72-4a86-bf8e-3f0a81fe0011]
SupportsShadeCmd=y
SupportsShading=y
SupportsStereo=y
AddToMenu=y
AllowObjectAssignment=y
ShadedPipelineRequired=y
WireframePipelineRequired=y
PipelineLocked=n
Order=12
DerivedFrom=cae60bae-2d51-4299-abf7-a339fca86f3b
Name=SunLite SketchUp
XrayAllObjects=n
IgnoreHighlights=n
DisableConduits=n
DisableTransparency=n
BBoxMode=0
RealtimeDisplayId=00000000-0000-0000-0000-000000000000
PipelineId=952b2830-ce8a-4b4f-935a-8cd570d162c7
[DisplayMode\d6c7f38a-5d72-4a86-bf8e-3f0a81fe0011\View settings]
UseDocumentGrid=n
DrawGrid=n
DrawAxes=n
DrawZAxis=n
DrawWorldAxes=n
ShowGridOnTop=n
ShowTransGrid=n
BlendGrid=n
GridTrans=60
DrawTransGridPlane=n
GridPlaneTrans=90
PlaneVisibility=0
AxesPercentage=100
PlaneUsesGridColor=n
GridPlaneColor=0,0,0
WorldAxesColor=0
WxColor=150,75,75
WyColor=75,150,75
WzColor=0,0,150
GroundPlaneUsage=0
CustomGroundPlaneShow=n
CustomGroundPlaneAltitude=0
CustomGroundPlaneAutomaticAltitude=y
CustomGroundPlaneShadowOnly=y
LinearWorkflowUsage=0
CustomLinearWorkflowPreProcessColors=n
CustomLinearWorkflowPreProcessTextures=n
CustomLinearWorkflowPostProcessFrameBuffer=n
CustomLinearWorkflowPreProcessGamma=1
CustomLinearWorkflowPostProcessGamma=1
FillMode=3
SolidColor=153,189,144
GradTopLeft=75,158,235
GradBotLeft=36,66,84
GradTopRight=200,200,200
GradBotRight=140,140,140
BackgroundBitmap=
ShowClippingPlanes=y
ClippingShowXSurface=y
ClippingShowXEdges=y
ClippingClipSelected=y
ClippingShowCP=n
ClippingSurfaceUsage=0
ClippingEdgesUsage=2
ClippingCPUsage=0
ClippingCPTrans=95
ClippingEdgeThickness=3
ClippingSurfaceColor=128,128,128
ClippingEdgeColor=0,0,0
ClippingCPColor=255,255,255
HorzScale=1
VertScale=1
[DisplayMode\d6c7f38a-5d72-4a86-bf8e-3f0a81fe0011\Shading]
CullBackfaces=n
ShadeVertexColors=n
SingleWireColor=n
WireColor=0,0,0
ShadeSurface=y
UseObjectMaterial=y
UseObjectBFMaterial=n
BakeTextures=y
ShowDecals=y
SurfaceColorWriting=y
ShadingEffect=0
ParallelLineWidth=2
ParallelLineSeparation=3
ParallelLineRotation=0
[DisplayMode\d6c7f38a-5d72-4a86-bf8e-3f0a81fe0011\Shading\Material]
UseBackMaterial=n
FrontIsCustom=n
BackIsCustom=n
[DisplayMode\d6c7f38a-5d72-4a86-bf8e-3f0a81fe0011\Shading\Material\Front Material]
FlatShaded=n
OverrideObjectColor=n
OverrideObjectTransparency=n
OverrideObjectReflectivity=y
Diffuse=126,126,126
Shine=0
Specular=255,255,255
Transparency=0
Reflectivity=0
ShineIntensity=100
Luminosity=0
[DisplayMode\d6c7f38a-5d72-4a86-bf8e-3f0a81fe0011\Shading\Material\Back Material]
FlatShaded=n
OverrideObjectColor=n
OverrideObjectTransparency=n
OverrideObjectReflectivity=y
Diffuse=126,126,126
Shine=0
Specular=255,255,255
Transparency=0
Reflectivity=0
ShineIntensity=100
Luminosity=0
[DisplayMode\d6c7f38a-5d72-4a86-bf8e-3f0a81fe0011\Lighting]
ShowLights=n
UseHiddenLights=n
UseLightColor=n
LightingScheme=2
Luminosity=0
AmbientColor=102,102,102
LightCount=0
CastShadows=n
ShadowMapSize=16448
SkylightShadowQuality=0
NumSamples=12
ShadowMapType=2
ShadowBitDepth=32
ShadowColor=0,0,0
ShadowIntensity=100
ShadowBias=10,12,0
ShadowBlur=0
TransparencyTolerance=40
PerPixelLighting=y
ShadowClippingUsage=0
ShadowClippingRadius=0
[DisplayMode\d6c7f38a-5d72-4a86-bf8e-3f0a81fe0011\Objects\Surfaces]
SurfaceKappaHair=n
HighlightSurfaces=n
ShowIsocurves=n
IsoThicknessUsed=n
IsocurveThickness=1
SingleIsoColor=y
IsoColor=0,0,0
ShowEdges=y
ShowNakedEdges=y
ShowTangentEdges=y
ShowTangentSeams=y
ShowNonmanifoldEdges=n
ShowEdgeEndpoints=n
EdgeThickness=1
EdgeColorUsage=2
NakedEdgeThickness=2
NakedEdgeColorUsage=3
EdgeColor=0,0,0
NakedEdgeColor=0,0,0
EdgePattern=-1
NakedEdgePattern=-1
SurfaceThicknessUsage=1
SurfaceEdgeThicknessScale=2
SurfaceEdgeApplyPattern=y
SurfaceNakedEdgeUseNormalEdgeThickness=y
SurfaceNakedEdgeThicknessScale=2
SurfaceNakedEdgeApplyPattern=y
ShowFlatSurfaceIsos=n
[DisplayMode\d6c7f38a-5d72-4a86-bf8e-3f0a81fe0011\Objects\Meshes]
HighlightMeshes=n
SingleMeshWireColor=n
MeshWireColor=0,0,0
MeshWireThickness=1
MeshWirePattern=-1
ShowMeshWires=n
ShowMeshVertices=n
MeshVertexSize=0
ShowMeshEdges=n
ShowMeshNakedEdges=n
ShowMeshNonmanifoldEdges=n
[DisplayMode\d6c7f38a-5d72-4a86-bf8e-3f0a81fe0011\Objects\SubD]
SmoothVisible=n
CreaseVisible=n
NonmanifoldVisible=n
BoundaryVisible=n
SmoothColor=255,255,255
CreaseColor=255,255,255
NonmanifoldColor=255,255,255
BoundaryColor=255,255,255
[DisplayMode\d6c7f38a-5d72-4a86-bf8e-3f0a81fe0011\Objects\Curves]
ShowCurvatureHair=n
ShowCurves=y
SingleCurveColor=y
CurveColor=0,0,0
CurveThickness=1
CurveTrans=0
CurvePattern=-1
";
    }
}
