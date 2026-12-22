namespace CHDStudio.Models;

/// <summary>Input used to derive the geometry of a blank hard-disk CHD.</summary>
internal enum BlankHdGeometryMode
{
    /// <summary>Guess CHS geometry from a requested disk size.</summary>
    Size = 0,

    /// <summary>Use explicit cylinders, heads and sectors.</summary>
    Chs = 1,

    /// <summary>Use one of CHDSharp's built-in hard-disk templates.</summary>
    Template = 2
}
