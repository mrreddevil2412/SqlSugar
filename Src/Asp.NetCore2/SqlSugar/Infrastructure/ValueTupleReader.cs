using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace SqlSugar
{
    /// <summary>
    /// Reads rows into ValueTuple by column position, any number of elements (from the 8th on they sit in nested tuples).
    /// </summary>
    internal static class ValueTupleReader
    {
        private const int NestedIndex = 7;

        internal static bool IsValueTuple(Type type)
        {
            return type.IsValueType && type.IsGenericType && type.FullName?.StartsWith("System.ValueTuple`") == true;
        }

        internal static List<T> ReadList<T>(IDataReader reader)
        {
            var result = new List<T>();
            var types = GetElementTypes(typeof(T), reader);
            while (reader.Read())
            {
                result.Add((T)Create(typeof(T), reader, types, 0));
            }
            return result;
        }

        internal static async Task<List<T>> ReadListAsync<T>(IDataReader reader)
        {
            var result = new List<T>();
            var types = GetElementTypes(typeof(T), reader);
            while (await ((DbDataReader)reader).ReadAsync())
            {
                result.Add((T)Create(typeof(T), reader, types, 0));
            }
            return result;
        }

        private static List<Type> GetElementTypes(Type tupleType, IDataRecord record)
        {
            var types = new List<Type>();
            for (var type = tupleType; type != null;)
            {
                var arguments = type.GetGenericArguments();
                types.AddRange(arguments.Take(NestedIndex));
                type = arguments.Length > NestedIndex ? arguments[NestedIndex] : null;
            }
            Check.ExceptionEasy(record.FieldCount < types.Count,
                $"The tuple has {types.Count} elements but the query returns {record.FieldCount} columns",
                $"元组有 {types.Count} 个元素，但查询只返回 {record.FieldCount} 列");
            return types;
        }

        private static object Create(Type tupleType, IDataRecord record, List<Type> types, int start)
        {
            var count = Math.Min(types.Count - start, NestedIndex);
            var isNested = types.Count - start > NestedIndex;
            var values = new object[isNested ? count + 1 : count];
            for (int i = 0; i < count; i++)
            {
                values[i] = GetValue(record, start + i, types[start + i]);
            }
            if (isNested)
            {
                values[NestedIndex] = Create(tupleType.GetGenericArguments()[NestedIndex], record, types, start + NestedIndex);
            }
            return Activator.CreateInstance(tupleType, values);
        }

        private static object GetValue(IDataRecord record, int index, Type type)
        {
            if (record.IsDBNull(index))
            {
                return type.IsValueType ? Activator.CreateInstance(type) : null;
            }
            var value = record.GetValue(index);
            if (type.IsInstanceOfType(value))
            {
                return value;
            }
            var underType = UtilMethods.GetUnderType(type);
            if (underType.IsEnum)
            {
                return value is string text ? Enum.Parse(underType, text) : Enum.ToObject(underType, Convert.ToInt64(value));
            }
            if (underType == UtilConstants.StringType)
            {
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            }
            if (underType == UtilConstants.DateType && value.GetType().FullName == "System.DateOnly")
            {
                return DateTime.ParseExact(UtilMethods.GetDateText(value), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            if (underType == typeof(TimeSpan) && value.GetType().FullName == "System.TimeOnly")
            {
                return TimeSpan.Parse(UtilMethods.GetTimeText(value), CultureInfo.InvariantCulture);
            }
            return UtilMethods.To(value, type);
        }
    }
}
