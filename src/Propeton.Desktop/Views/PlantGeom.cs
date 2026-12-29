using System.Windows;

namespace Propeton.Desktop.Views;

/// <summary>
/// One geometry for the production-screen plant drawing (canvas 760 x 520). The drawing and the moving-material animation both read
/// these numbers, so material can only travel inside the pictured bins, belts, pipes, hoppers and silos.
/// Flow = aggregate bins 4-1 (left to right) -> weigh belt -> incline belt -> aggregate hopper -> mixer; cement silos 1-4 -> screw collector -> cement hopper -> mixer;
/// water hopper, additive tank -> mixer; mixer door -> truck.
/// </summary>
public static class PlantGeom
{
    public const double W = 760, H = 520;

    // aggregate bins (البنكرات): body, funnel, gate, then the weigh belt right under the gates
    public const double BinW = 58, BinTop = 130, BinBody = 84, OutletY = 268, GateH = 6, BeltY = 288, BeltThick = 12, BeltX1 = 14, BeltX2 = 296;
    /// <summary>Bin i (0 = AG1) as the plant stands: from the right رمل، مازار، فولي، عدسي. Everything of a bin (name, weight, gate) is placed by this one number.</summary>
    public static double BinX(int i) => 20 + (3 - i) * 66;
    public static double BinCx(int i) => BinX(i) + BinW / 2;
    public static readonly Point InclStart = new(BeltX2, BeltY), InclEnd = new(372, 242);

    // collecting hoppers above the mixer (all discharge into the mixer top)
    public const double HopTop = 254, HopBody = 24, HopOutY = 296;
    public const double AggCx = 372, AggW = 60, AddCx = 428, AddW = 20, WatCx = 470, WatW = 36, CemCx = 520, CemW = 46;

    // cement silos (S1..S4 left to right), screw collector under them, drop into the cement hopper
    public const double SiloW = 40, SiloTop = 96, SiloBody = 100, SiloOutY = 230, CollectorY = 246;
    public static double SiloX(int i) => 548 + i * 48;
    public static double SiloCx(int i) => SiloX(i) + SiloW / 2;

    // mixer and truck sprites
    public static readonly Rect Mixer = new(350, 300, 190, 150);
    public static readonly Rect Truck = new(293, 442, 150, 63);
    public static readonly Point Door = new(445, 448);

    // right-hand information column
    public const double ColX = 556, ColW = 192;
}
