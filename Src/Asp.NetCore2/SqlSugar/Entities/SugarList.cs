using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SqlSugar
{
    public class MappingTableList : List<MappingTable>
    {
        // The Add methods below run hundreds of times per client. They remove with a loop: RemoveAll needs a closure and a delegate per call.
        private void RemoveEntity(string entityName)
        {
            for (var i = this.Count - 1; i >= 0; i--)
            {
                if (this[i].EntityName.Equals(entityName, StringComparison.OrdinalIgnoreCase))
                    this.RemoveAt(i);
            }
        }
        public void Add(string entityName, string dbTableName)
        {
            RemoveEntity(entityName);
            this.Add(new MappingTable() { EntityName = entityName, DbTableName = dbTableName });
        }
        public void Add(string entityName, string dbTableName, string dbTableShortName)
        {
            RemoveEntity(entityName);
            this.Add(new MappingTable() { EntityName = entityName, DbTableName = dbTableName, DbShortTaleName = dbTableShortName });
        }
        public new void Clear()
        {
            this.RemoveAll(it => true);
        }
    }

    public class IgnoreColumnList : List<IgnoreColumn>
    {
        public void Add(string propertyName, string EntityName)
        {
            for (var i = this.Count - 1; i >= 0; i--)
            {
                if (this[i].EntityName == EntityName && this[i].PropertyName.Equals(propertyName, StringComparison.CurrentCultureIgnoreCase))
                    this.RemoveAt(i);
            }
            this.Add(new IgnoreColumn() { PropertyName = propertyName, EntityName = EntityName });
        }

        public new void Clear()
        {
            this.RemoveAll(it => true);
        }
    }

    public class MappingColumnList : List<MappingColumn>
    {
        public void Add(string propertyName, string dbColumnName, string entityName)
        {
            for (var i = this.Count - 1; i >= 0; i--)
            {
                if (this[i].EntityName == entityName && this[i].PropertyName.Equals(propertyName, StringComparison.CurrentCultureIgnoreCase))
                    this.RemoveAt(i);
            }
            this.Add(new MappingColumn() { PropertyName = propertyName, DbColumnName = dbColumnName, EntityName = entityName });
            _version++;
        }
        public new void Clear()
        {
            this.RemoveAll(it => true);
            _version++;
        }

        // doji patch (sqlsugar-mapping-column-index): chỉ mục (entity, property) thay cho FirstOrDefault quét cả danh sách
        // ở mỗi tên cột. Danh sách nở theo InitMappingInfo (mọi cột của mọi entity đã dùng trong client), nên quét tuyến tính
        // là O(cột × mapping) mỗi câu SQL — chiếm ~1/3 CPU managed của pod Admin dưới tải (profile 06/12/2026).
        // Dựng lại khi _version (Add/Clear của lớp này) hoặc Count đổi; List.Add/Remove gốc gọi thẳng chỉ bắt được qua Count.
        // So khớp OrdinalIgnoreCase thay CurrentCultureIgnoreCase: tên entity/property là định danh C# ASCII, hai cách cho cùng
        // kết quả; comparer theo culture còn không cố định được vì culture đổi theo request. Trùng khoá: phần tử ĐẦU thắng như FirstOrDefault.
        private int _version;
        private Dictionary<string, Dictionary<string, MappingColumn>> _index;
        private int _indexVersion = -1;
        private int _indexCount = -1;

        /// <summary>Mapping của (entityName, propertyName), không phân biệt hoa thường; null khi không có.</summary>
        public MappingColumn FindColumn(string entityName, string propertyName)
        {
            if (entityName == null || propertyName == null)
                return null;
            Dictionary<string, MappingColumn> columns;
            MappingColumn result;
            return GetIndex().TryGetValue(entityName, out columns) && columns.TryGetValue(propertyName, out result) ? result : null;
        }

        /// <summary>Same result as FirstOrDefault(EntityName == entityName, PropertyName == propertyName), through the index.</summary>
        internal MappingColumn FindColumnExact(string entityName, string propertyName)
        {
            var found = FindColumn(entityName, propertyName);
            if (found == null || (found.EntityName == entityName && found.PropertyName == propertyName))
                return found;
            // Names that differ only by case share one index slot: fall back to the original scan.
            return this.FirstOrDefault(it => it.EntityName == entityName && it.PropertyName == propertyName);
        }

        /// <summary>Same result as FirstOrDefault(EntityName == entityName, PropertyName equal ignoring case), through the index.</summary>
        internal MappingColumn FindColumnInEntity(string entityName, string propertyName)
        {
            var found = FindColumn(entityName, propertyName);
            if (found == null || found.EntityName == entityName)
                return found;
            return this.FirstOrDefault(it => it.EntityName == entityName && it.PropertyName.Equals(propertyName, StringComparison.CurrentCultureIgnoreCase));
        }

        /// <summary>
        /// Adds the renamed columns of an entity that are not mapped yet. Runs for every query, so a mapped entity costs one
        /// index lookup per column; the original scanned the whole list for each column (O(columns * mappings)).
        /// The list ends up with the same items in the same order as the original loop.
        /// </summary>
        internal void AddMissing(EntityInfo entityInfo)
        {
            var entityName = entityInfo.EntityName;
            List<MappingColumn> missing = null;
            foreach (var item in entityInfo.Columns)
            {
                if (item.IsIgnore || item.PropertyName == item.DbColumnName || !item.DbColumnName.HasValue())
                    continue;
                var found = FindColumn(entityName, item.PropertyName);
                if (item.EntityName != entityName || (found != null && (found.EntityName != entityName || found.PropertyName != item.PropertyName)))
                {
                    AddMissingByScan(entityInfo);
                    return;
                }
                if (found == null)
                    (missing ?? (missing = new List<MappingColumn>())).Add(new MappingColumn() { PropertyName = item.PropertyName, DbColumnName = item.DbColumnName, EntityName = entityName });
            }
            if (missing == null)
                return;

            // Copy on write, like GetIndex: a concurrent reader sees the old or the new index, never one being filled.
            var index = GetIndex();
            Dictionary<string, MappingColumn> current;
            var columns = index.TryGetValue(entityName, out current)
                ? new Dictionary<string, MappingColumn>(current, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, MappingColumn>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in missing)
            {
                if (!columns.TryAdd(item.PropertyName, item))
                {
                    AddMissingByScan(entityInfo);
                    return;
                }
            }
            var newIndex = new Dictionary<string, Dictionary<string, MappingColumn>>(index, StringComparer.OrdinalIgnoreCase);
            newIndex[entityName] = columns;
            this.AddRange(missing);
            _index = newIndex;
            _indexCount = this.Count;
            _indexVersion = _version;
        }

        // The original loop, kept for names that differ only by case.
        private void AddMissingByScan(EntityInfo entityInfo)
        {
            foreach (var item in entityInfo.Columns.Where(it => it.IsIgnore == false))
            {
                if (!this.Any(it => it.EntityName == entityInfo.EntityName && it.PropertyName == item.PropertyName))
                    if (item.PropertyName != item.DbColumnName && item.DbColumnName.HasValue())
                        this.Add(item.PropertyName, item.DbColumnName, item.EntityName);
            }
        }

        private Dictionary<string, Dictionary<string, MappingColumn>> GetIndex()
        {
            var index = _index;
            if (index != null && _indexVersion == _version && _indexCount == this.Count)
                return index;
            var version = _version;
            var count = this.Count;
            index = new Dictionary<string, Dictionary<string, MappingColumn>>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in this.ToArray())
            {
                if (item?.EntityName == null || item.PropertyName == null)
                    continue;
                Dictionary<string, MappingColumn> columns;
                if (!index.TryGetValue(item.EntityName, out columns))
                {
                    columns = new Dictionary<string, MappingColumn>(StringComparer.OrdinalIgnoreCase);
                    index.Add(item.EntityName, columns);
                }
                columns.TryAdd(item.PropertyName, item);
            }
            // Gán chỉ mục mới rồi mới gán version: người đọc song song thấy chỉ mục cũ hoặc mới, không thấy chỉ mục đang dựng.
            _index = index;
            _indexCount = count;
            _indexVersion = version;
            return index;
        }
    }


    public class QueueList : List<QueueItem>
    {
        public void Add(string sql, SugarParameter[] parameters)
        {
            this.Add(new QueueItem() { Sql = sql, Parameters = parameters });
        }
        public void Add(string sql, List<SugarParameter> parameters)
        {
            if (parameters == null)
                parameters = new List<SugarParameter>();
            this.Add(new QueueItem() { Sql = sql, Parameters = parameters.ToArray() });
        }
        public new void Clear()
        {
            this.RemoveAll(it => true);
        }
    }
}
