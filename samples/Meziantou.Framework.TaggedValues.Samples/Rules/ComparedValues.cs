namespace Sample.Rules;

public sealed class ComparedValues
{
    public void Reported(Order order, Project project, List<Order> orders)
    {
        #region TaggedValues_MFTV0001
        _ = order.Id == project.Id;                         // MFTV0001
        _ = order.Id.Equals(project.Id);                    // MFTV0001
        _ = orders.Where(item => item.Id == project.Id);    // MFTV0001
        #endregion
    }

    #region TaggedValues_MFTV0001_Patterns
    [ValueTag("OrderNumber")] public const int FirstOrder = 1;
    [ValueTag("ProjectNumber")] public const int FirstProject = 1;
    [ValueTag("ProjectNumber")] public const int LastProject = 999;

    public static bool IsFirst([ValueTag("OrderNumber")] int orderNumber) => orderNumber is FirstOrder; // ok

    public static string GetKind([ValueTag("OrderNumber")] int orderNumber) => orderNumber switch
    {
        FirstProject => "first",  // MFTV0001
        > LastProject => "other", // MFTV0001
        _ => "order",
    };
    #endregion

    public void Fixed(Order order, Project project, List<Order> orders)
    {
        #region TaggedValues_MFTV0001_Fixed
        _ = order.ProjectId == project.Id;
        _ = order.ProjectId.Equals(project.Id);
        _ = orders.Where(item => item.ProjectId == project.Id);
        #endregion
    }
}
