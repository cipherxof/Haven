using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace Avalonia3DControl.Rendering
{
    /// <summary>
    /// What the graphics card holds for the things of a scene. It has to be deleted when they are not in the scene any
    /// more, because nothing else frees it. When they come back, it is made again.
    /// </summary>
    internal sealed class SceneCache<TKey, TValue>(Func<TKey, TValue> create, Action<TValue> delete)
        where TKey : class
    {
        private readonly Dictionary<TKey, TValue> _values = [];

        public TValue Get(TKey key)
        {
            if (!_values.TryGetValue(key, out var value))
            {
                _values[key] = value = create(key);
            }
            return value;
        }

        public bool TryGet(TKey key, [MaybeNullWhen(false)] out TValue value) => _values.TryGetValue(key, out value);

        public void Remove(TKey key)
        {
            if (_values.Remove(key, out var value))
            {
                delete(value);
            }
        }

        /// <summary>Deletes everything that belongs to other things than these.</summary>
        public void Keep(IReadOnlySet<TKey> used)
        {
            foreach (var key in _values.Keys.Where(key => !used.Contains(key)).ToArray())
            {
                Remove(key);
            }
        }

        public void Clear()
        {
            foreach (var value in _values.Values)
            {
                delete(value);
            }
            _values.Clear();
        }
    }
}
