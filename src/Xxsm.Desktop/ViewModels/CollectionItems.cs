namespace Xxsm.Desktop.ViewModels;

/// <summary>Fills collections in order, retaining each item's ordinary Add notification.</summary>
internal static class CollectionItems
{
    public static void Append<T>(ICollection<T> target, IEnumerable<T> source)
    {
        foreach (var item in source)
        {
            target.Add(item);
        }
    }

    public static void Append<TSource, T>(ICollection<T> target, IEnumerable<TSource> source, Func<TSource, T> create)
    {
        foreach (var item in source)
        {
            target.Add(create(item));
        }
    }

    /// <summary>Clears first, then obtains the source so Reset observers can affect what is refilled.</summary>
    public static void Replace<T>(ICollection<T> target, Func<IEnumerable<T>> source)
    {
        target.Clear();
        Append(target, source());
    }

    public static void Replace<TSource, T>(ICollection<T> target, Func<IEnumerable<TSource>> source, Func<TSource, T> create)
    {
        target.Clear();
        Append(target, source(), create);
    }
}
