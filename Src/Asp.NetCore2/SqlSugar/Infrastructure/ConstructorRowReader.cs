using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;

namespace SqlSugar
{
    /// <summary>
    /// Reads a row straight into an anonymous type or positional record made of simple values,
    /// instead of writing the row to JSON and parsing it back.
    /// Create returns null for anything it cannot prove equal to the JSON path, which then handles the result.
    /// </summary>
    internal static class ConstructorRowReader<T>
    {
        /// <summary>One entry per column layout; more layouts than this for one type means generated SQL, which stays on the JSON path.</summary>
        private const int MaxLayouts = 64;
        private static readonly ConcurrentDictionary<string, Func<DbDataReader, T>> Readers = new ConcurrentDictionary<string, Func<DbDataReader, T>>();
        private static readonly ConstructorInfo Constructor = GetConstructor();
        private static readonly PropertyInfo[] Properties = Constructor == null ? null : GetConstructorProperties(Constructor);

        internal static Func<DbDataReader, T> Create(IDataReader reader, Func<string, string> getPropertyName)
        {
            if (Properties == null || !(reader is DbDataReader))
            {
                return null;
            }
            var names = new string[reader.FieldCount];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = getPropertyName(reader.GetName(i));
            }
            var ordinals = new int[Properties.Length];
            var layout = new StringBuilder();
            for (int i = 0; i < ordinals.Length; i++)
            {
                ordinals[i] = GetOrdinal(names, Properties[i].Name);
                if (ordinals[i] < 0)
                {
                    return null;
                }
                layout.Append(ordinals[i]).Append(reader.GetFieldType(ordinals[i])?.FullName).Append('|');
            }
            var key = layout.ToString();
            if (Readers.TryGetValue(key, out var result))
            {
                return result;
            }
            return Readers.Count >= MaxLayouts ? null : Readers.GetOrAdd(key, Build(reader, ordinals));
        }

        private static Func<DbDataReader, T> Build(IDataReader reader, int[] ordinals)
        {
            var row = Expression.Parameter(typeof(DbDataReader), "row");
            var arguments = new Expression[ordinals.Length];
            for (int i = 0; i < ordinals.Length; i++)
            {
                arguments[i] = ReadColumn(row, ordinals[i], reader.GetFieldType(ordinals[i]), Properties[i].PropertyType);
                if (arguments[i] == null)
                {
                    return null;
                }
            }
            return Expression.Lambda<Func<DbDataReader, T>>(Expression.New(Constructor, arguments), row).Compile();
        }

        private static Expression ReadColumn(ParameterExpression row, int ordinal, Type column, Type property)
        {
            var target = Nullable.GetUnderlyingType(property) ?? property;
            if (column == null || !SimpleTypes.Contains(column.FullName))
            {
                return null;
            }
            Expression value = Expression.Call(row, GetFieldValue.MakeGenericMethod(column), Expression.Constant(ordinal));
            if (column != target)
            {
                value = ConvertNumber(value, column, target);
                if (value == null)
                {
                    return null;
                }
            }
            if (property == target && !ReadsNullAsDefault(target))
            {
                // A null fails here, and the JSON path then reports it.
                return value;
            }
            return Expression.Condition(
                Expression.Call(row, IsDBNull, Expression.Constant(ordinal)),
                Expression.Default(property),
                property == target ? value : Expression.Convert(value, property));
        }

        /// <summary>The non-nullable types for which the JSON path has always turned a null column into the default value.</summary>
        private static bool ReadsNullAsDefault(Type type)
        {
            return type == typeof(string) || type == typeof(int) || type == typeof(long) || type == typeof(decimal)
                || type == typeof(double) || type == typeof(Guid) || type == typeof(DateTime);
        }

        /// <summary>The conversions the JSON path makes between numbers; null when it would do anything else.</summary>
        private static Expression ConvertNumber(Expression value, Type column, Type target)
        {
            var isInteger = column == typeof(short) || column == typeof(int) || column == typeof(long);
            if (target.IsEnum)
            {
                return isInteger ? Expression.Convert(value, target) : null;
            }
            if (target == typeof(int) || target == typeof(long))
            {
                if (isInteger)
                {
                    return Expression.ConvertChecked(value, target);
                }
                return column == typeof(decimal)
                    ? Expression.Call(typeof(Convert), target == typeof(int) ? nameof(Convert.ToInt32) : nameof(Convert.ToInt64), null, value)
                    : null;
            }
            return target == typeof(decimal) && isInteger ? Expression.Convert(value, target) : null;
        }

        private static int GetOrdinal(string[] names, string property)
        {
            var index = Array.IndexOf(names, property);
            return index >= 0 ? index : Array.FindIndex(names, it => string.Equals(it, property, StringComparison.CurrentCultureIgnoreCase));
        }

        private static ConstructorInfo GetConstructor()
        {
            var constructors = typeof(T).GetConstructors();
            return constructors.Length == 1 && constructors[0].GetParameters().Length > 0 ? constructors[0] : null;
        }

        /// <summary>The property of each constructor argument, or null when the type is more than its constructor or is configured for JSON.</summary>
        private static PropertyInfo[] GetConstructorProperties(ConstructorInfo constructor)
        {
            var all = typeof(T).GetProperties();
            var result = constructor.GetParameters()
                .Select(p => all.FirstOrDefault(it => it.Name.EqualCase(p.Name) && it.PropertyType == p.ParameterType && (!p.HasDefaultValue || p.DefaultValue == null)))
                .ToArray();
            var isPlain = result.All(it => it != null)
                && result.Distinct().Count() == result.Length
                && all.All(it => !it.CanWrite || result.Contains(it))
                && !new MemberInfo[] { typeof(T), constructor }.Concat(all).Any(IsConfiguredForJson)
                && !typeof(T).GetFields().Any(it => !it.IsStatic);
            return isPlain ? result : null;
        }

        private static bool IsConfiguredForJson(MemberInfo member)
        {
            return member.GetCustomAttributesData().Any(it =>
                it.AttributeType.Namespace?.StartsWith("Newtonsoft") == true || it.AttributeType.Namespace == "System.Runtime.Serialization");
        }

        private static readonly MethodInfo GetFieldValue = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetFieldValue));
        private static readonly MethodInfo IsDBNull = typeof(DbDataReader).GetMethod(nameof(DbDataReader.IsDBNull));
        /// <summary>By name: DateOnly and TimeOnly do not exist on netstandard2.1.</summary>
        private static readonly HashSet<string> SimpleTypes = new HashSet<string>
        {
            "System.String", "System.Boolean", "System.Int16", "System.Int32", "System.Int64", "System.Single", "System.Double",
            "System.Decimal", "System.Guid", "System.DateTime", "System.DateOnly", "System.TimeOnly", "System.TimeSpan"
        };
    }
}
