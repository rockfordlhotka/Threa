using System;

namespace GameMechanics.Combat;

/// <summary>
/// Converts damage (or absorption) between damage classes.
/// </summary>
/// <remarks>
/// Each damage class is 10× the one below it (Class 2 = 10× Class 1, Class 3 = 100× Class 1,
/// Class 4 = 1000× Class 1). Damage applied within its own class is used as rolled; the
/// ×10 per class step only applies when one class meets a different class.
/// </remarks>
public static class DamageClassScaling
{
    /// <summary>
    /// Converts <paramref name="value"/> expressed in <paramref name="fromClass"/> to
    /// <paramref name="toClass"/>: ×10 for each class it moves down, ÷10 (rounded down)
    /// for each class it moves up. Classes below 1 are treated as Class 1.
    /// </summary>
    public static int Convert(int value, int fromClass, int toClass)
    {
        fromClass = Math.Max(1, fromClass);
        toClass = Math.Max(1, toClass);
        if (fromClass == toClass || value == 0)
            return value;

        int factor = Pow10(Math.Abs(fromClass - toClass));
        return fromClass > toClass
            ? SaturatingMultiply(value, factor)
            : value / factor;
    }

    private static int Pow10(int exponent)
    {
        int result = 1;
        for (int i = 0; i < exponent && result < int.MaxValue / 10; i++)
            result *= 10;
        return result;
    }

    private static int SaturatingMultiply(int value, int factor)
    {
        long product = (long)value * factor;
        return (int)Math.Clamp(product, int.MinValue, int.MaxValue);
    }
}
