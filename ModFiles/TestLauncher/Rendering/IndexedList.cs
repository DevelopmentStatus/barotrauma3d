namespace Barotrauma3D.Rendering;

/// <summary>
/// <c>foreach (var x in list.Each())</c> over an <see cref="IReadOnlyList{T}"/> by index. A plain foreach over the
/// interface boxes the list's enumerator, one allocation per loop; the light lists are looped per batch, limb and pass
/// every frame.
/// </summary>
internal static class IndexedList
{
    internal static Indexed<T> Each<T>(this IReadOnlyList<T> list) => new(list);

    internal readonly struct Indexed<T>(IReadOnlyList<T> list)
    {
        public Enumerator GetEnumerator() => new(list);

        internal struct Enumerator(IReadOnlyList<T> list)
        {
            private int index = -1;
            public readonly T Current => list[index];
            public bool MoveNext() => ++index < list.Count;
        }
    }
}
