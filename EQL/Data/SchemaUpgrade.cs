using Microsoft.EntityFrameworkCore;

namespace EQL.Data
{
    /// EnsureCreated() only builds a brand-new database; it never adds columns to an existing one.
    /// This adds columns introduced after the first release (SQLite or MySQL) so existing data is kept.
    /// Reload items.csv afterwards to fill them in.
    public static class SchemaUpgrade
    {
        private static readonly string[] NewItemTextColumns = { "Proc", "Worn", "Click", "Focus" };

        public static void Apply(EqlDbContext db)
        {
            bool sqlite = db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;
            string type = sqlite ? "TEXT" : "varchar(500)";

            foreach (var column in NewItemTextColumns)
            {
                if (ColumnExists(db, "Items", column)) continue;
                db.Database.ExecuteSqlRaw($"ALTER TABLE Items ADD COLUMN {column} {type} NULL");
            }
        }

        private static bool ColumnExists(EqlDbContext db, string table, string column)
        {
            bool sqlite = db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;
            // Ask the database's own catalog, so nothing fails (and nothing scary gets logged) when the column is missing.
            // (Each query is passed straight to SqlQuery so {table} and {column} become SQL parameters.)
            var count = sqlite
                ? db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM pragma_table_info({table}) WHERE name = {column}").AsEnumerable().First()
                : db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = {table} AND COLUMN_NAME = {column}").AsEnumerable().First();
            return count > 0;
        }
    }
}
