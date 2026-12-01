using System.Drawing;

namespace RhinoCraft
{
    internal sealed class BlockType
    {
        public string Key;        // english, used for layer names
        public string Name;       // display name
        public Color Top, Side;
        public StepSound Sound;
        public double Transparency;

        public BlockType(string key, string name, Color top, Color side, StepSound sound, double transparency = 0)
        {
            Key = key; Name = name; Top = top; Side = side; Sound = sound; Transparency = transparency;
        }
    }

    internal static class Blocks
    {
        public static readonly BlockType[] All =
        {
            new BlockType("Grass",   "草方块", Color.FromArgb(106, 170, 64),  Color.FromArgb(134, 96, 67),  StepSound.Grass),
            new BlockType("Dirt",    "泥土",   Color.FromArgb(134, 96, 67),   Color.FromArgb(121, 85, 58),  StepSound.Grass),
            new BlockType("Stone",   "石头",   Color.FromArgb(125, 125, 125), Color.FromArgb(112, 112, 112), StepSound.Stone),
            new BlockType("Cobble",  "圆石",   Color.FromArgb(110, 110, 110), Color.FromArgb(92, 92, 92),   StepSound.Stone),
            new BlockType("Planks",  "橡木木板", Color.FromArgb(162, 130, 78), Color.FromArgb(150, 118, 70), StepSound.Wood),
            new BlockType("Log",     "橡木原木", Color.FromArgb(176, 143, 87), Color.FromArgb(103, 80, 48), StepSound.Wood),
            new BlockType("Brick",   "砖块",   Color.FromArgb(150, 97, 83),   Color.FromArgb(134, 82, 70),  StepSound.Stone),
            new BlockType("Glass",   "玻璃",   Color.FromArgb(200, 230, 240), Color.FromArgb(180, 215, 228), StepSound.Glass, 0.6),
            new BlockType("Gold",    "金块",   Color.FromArgb(250, 216, 61),  Color.FromArgb(232, 190, 40), StepSound.Stone),
        };

        public const string UserStringKey = "RhinoCraftBlock";
        public const string LayerRoot = "RhinoCraft";
    }
}
