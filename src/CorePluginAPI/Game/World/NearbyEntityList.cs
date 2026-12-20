using System.Collections;

namespace QuantumCore.API.Game.World;

/// <summary>
/// The entities in view of an entity, as a struct over its list: a <c>foreach</c> on it uses the list's struct
/// enumerator, where a <c>foreach</c> over <see cref="IReadOnlyCollection{T}"/> boxed one per loop. Changing the list
/// while looping still throws, as before. LINQ still works (and still allocates, as before).
/// </summary>
#pragma warning disable CA1815 // a view over a list: comparing two of them means nothing
public readonly struct NearbyEntityList : IReadOnlyCollection<IEntity>
{
    private static readonly List<IEntity> Empty = [];
    private readonly List<IEntity>? _entities;

#pragma warning disable CA1002 // the List itself: its struct enumerator is the point
    public NearbyEntityList(List<IEntity> entities)
#pragma warning restore CA1002
    {
        _entities = entities;
    }

    // default (an unset mock, for one) reads as empty
    private List<IEntity> Entities => _entities ?? Empty;

    public int Count => Entities.Count;

    public bool Contains(IEntity entity) => Entities.Contains(entity);

    public List<IEntity>.Enumerator GetEnumerator() => Entities.GetEnumerator();

    IEnumerator<IEntity> IEnumerable<IEntity>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
#pragma warning restore CA1815
