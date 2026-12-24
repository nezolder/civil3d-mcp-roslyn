namespace Autodesk.AutoCAD.DatabaseServices
{
  public class Curve : RecipeFixtures.DbObject
  {
    public virtual double Length => throw new System.NotSupportedException();
    public double EndParam => 1;
    public double GetDistanceAtParameter(double value) => Length;
    public virtual RecipeFixtures.Point3d GetPointAtDist(double distance) => throw new System.NotSupportedException();
    public virtual RecipeFixtures.Point3d EndPoint => throw new System.NotSupportedException();
  }
}

namespace Autodesk.Civil
{
  public sealed class PointNotOnEntityException : System.Exception { }
  public enum FeatureLinePointType { PIPoint, AllPoints }
}
