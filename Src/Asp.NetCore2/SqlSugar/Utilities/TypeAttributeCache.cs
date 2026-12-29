using System;
using System.Collections.Concurrent;
using System.Reflection;

namespace SqlSugar
{
    /// <summary>
    /// Attributes declared on a type never change at run time, but GetCustomAttribute re-reads metadata on every call and
    /// GetEntityInfo / Queryable / Select ask for them on every query. One entry per entity type and attribute type.
    /// </summary>
    internal static class TypeAttributeCache
    {
        internal static TAttribute GetTypeAttribute<TAttribute>(this Type type) where TAttribute : Attribute
        {
            return Cache<TAttribute>.Items.GetOrAdd(type, it => it.GetCustomAttribute<TAttribute>());
        }

        private static class Cache<TAttribute> where TAttribute : Attribute
        {
            internal static readonly ConcurrentDictionary<Type, TAttribute> Items = new ConcurrentDictionary<Type, TAttribute>();
        }
    }
}
