using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Reference
{
  public static class ResultValues
  {
    private static readonly List<ResultValue> resultValues = new List<ResultValue>
    {
      new ResultValue(-10, "Terrible", -3, -3, -3, -3),
      new ResultValue(-9, "Terrible", -3, -3, -3, -3),
      new ResultValue(-8, "Horrible", -2, -2, -3, -3), // RVe/RVx: the chart's -9/-8 row, "-3 / -2 AV (2 rnds)"
      new ResultValue(-7, "Horrible", -2, -2, -2, -2),
      new ResultValue(-6, "Worse", -2, -2, -2, -2),
      new ResultValue(-5, "Worse", -2, -2, -1, -1),
      new ResultValue(-4, "Bad", -1, -1, -1, -1),
      new ResultValue(-3, "Bad", -1, -1, 0, 0),
      new ResultValue(-2, "Fail", 0, 0, 0, 0),
      new ResultValue(-1, "Fail", 0, 0, 0, 0),
      new ResultValue(0, "Fair", 0, 1, 1, 1),
      new ResultValue(1, "Fair", 0, 1, 1, 1),
      new ResultValue(2, "Fair", 1, 1, 2, 2),
      new ResultValue(3, "Fair", 1, 1, 2, 2),
      new ResultValue(4, "Good", 2, 2, 3, 4),
      new ResultValue(5, "Good", 2, 2, 3, 4),
      new ResultValue(6, "Good", 2, 2, 4, 8),
      new ResultValue(7, "Good", 2, 2, 5, 8),
      new ResultValue(8, "Great", 3, 3, 6, 16),
      new ResultValue(9, "Great", 3, 3, 7, 32),
      new ResultValue(10, "Great", 3, 3, 8, 64),
      new ResultValue(11, "Great", 3, 3, 9, 128),
      new ResultValue(12, "Superb", 4, 4, 10, 256),
      new ResultValue(13, "Superb", 4, 4, 12, 512),
      new ResultValue(14, "Superb", 4, 4, 14, 1024),
      new ResultValue(15, "Superb", 4, 4, 14, 1024),
      new ResultValue(16, "Superb", 4, 4, 14, 1024),
      new ResultValue(17, "Superb", 4, 4, 14, 1024),
      new ResultValue(18, "Superb", 4, 4, 14, 1024)
    };

    /// <summary>
    /// Gets a result value descriptor for an RV value
    /// </summary>
    /// <param name="resultValue">RV value</param>
    /// <returns></returns>
    public static ResultValue GetResult(int resultValue)
    {
      if (resultValue < -10)
        resultValue = -10;
      else if (resultValue > 18)
        resultValue = 18;

      return resultValues.Where(r => r.RV == resultValue).First();
    }
  }

  public class ResultValue
  {
    /// <summary>
    /// Gets the RV value
    /// </summary>
    public int RV { get; private set; }
    /// <summary>
    /// Gets the RVr (text description) value
    /// </summary>
    public string RVr { get; private set; }
    /// <summary>
    /// Gets the RVs (damage SV) value
    /// </summary>
    public int RVs { get; private set; }
    /// <summary>
    /// Gets the RVa (armor adjustment) value
    /// </summary>
    public int RVa { get; private set; }
    /// <summary>
    /// Gets the RVe (energy) value
    /// </summary>
    public int RVe { get; private set; }
    /// <summary>
    /// gets the RVx (exponential) value
    /// </summary>
    public int RVx { get; private set; }
    /// <summary>
    /// Gets a value indicating whether the result is successful
    /// </summary>
    public bool Success { get => RV >= 0; }

    internal ResultValue(int rv, string rvr, int rvs, int rva, int rve, int rvx)
    {
      RV = rv;
      RVr = rvr;
      RVs = rvs;
      RVa = rva;
      RVe = rve;
      RVx = rvx;
    }
  }

}
