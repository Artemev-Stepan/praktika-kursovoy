using System;
using System.Data;

namespace concept_FabricaStore
{
    internal sealed class SaleTotals
    {
        public decimal Meters { get; }
        public decimal Subtotal { get; }
        public int DiscountPercent { get; }
        public decimal AmountDue { get; }
        public decimal DiscountAmount { get { return Subtotal - AmountDue; } }

        private SaleTotals(decimal meters, decimal subtotal, int percent, decimal amountDue)
        {
            Meters = meters;
            Subtotal = subtotal;
            DiscountPercent = percent;
            AmountDue = amountDue;
        }

        internal static SaleTotals Calculate(decimal meters, decimal subtotal)
        {
            int percent = meters < 10m ? 0 : (int)Math.Min(100m, 15m + 5m * Math.Floor((meters - 10m) / 5m));
            decimal discount = Math.Round(subtotal * percent / 100m, 2, MidpointRounding.AwayFromZero);
            return new SaleTotals(meters, subtotal, percent, subtotal - discount);
        }

        internal static SaleTotals FromOrder(DataRow row)
        {
            return new SaleTotals(Convert.ToDecimal(row["Meters"]), Convert.ToDecimal(row["Subtotal"]),
                Convert.ToInt32(row["DiscountPercent"]), Convert.ToDecimal(row["TotalAmount"]));
        }

        internal const string OrderSql =
            "SELECT s.SaleDate, s.CustomerName, u.FullName, s.TotalAmount, s.DiscountPercent, COUNT(i.Id) AS ItemCount, " +
            "COALESCE(SUM(i.Meters), 0) AS Meters, COALESCE(SUM(i.Sum), 0) AS Subtotal " +
            "FROM sales s JOIN users u ON u.Id = s.UserId LEFT JOIN saleitems i ON i.SaleId = s.Id " +
            "WHERE s.Id = ? AND (? = 0 OR s.UserId = ?) " +
            "GROUP BY s.Id, s.SaleDate, s.CustomerName, u.FullName, s.TotalAmount, s.DiscountPercent";

        internal static DataTable ReadOrder(Database db, long sale, Session session)
        {
            long seller = session.Role == "Продавец" ? session.Id : 0;
            DataTable order = db.Query(OrderSql, sale, seller, seller);
            if (!session.IsGuest && order.Rows.Count != 0) return order;
            order.Dispose();
            throw new InvalidOperationException("Заказ не найден или недоступен.");
        }

        internal static void RequireAccess(Database db, long sale, Session session, bool forUpdate = false)
        {
            long seller = session.Role == "Продавец" ? session.Id : 0;
            using (DataTable order = db.Query("SELECT Id FROM sales WHERE Id = ? AND (? = 0 OR UserId = ?)" +
                (forUpdate ? " FOR UPDATE" : ""), sale, seller, seller))
                if (session.IsGuest || order.Rows.Count == 0)
                    throw new InvalidOperationException("Заказ не найден или недоступен для изменения.");
        }

        internal static void Save(Database db, long sale)
        {
            using (DataTable lines = db.Query("SELECT COALESCE(SUM(Meters), 0), COALESCE(SUM(Sum), 0) FROM saleitems WHERE SaleId = ?", sale))
            {
                SaleTotals totals = Calculate(Convert.ToDecimal(lines.Rows[0][0]), Convert.ToDecimal(lines.Rows[0][1]));
                db.Execute("UPDATE sales SET DiscountPercent = ?, TotalAmount = ? WHERE Id = ?",
                    totals.DiscountPercent, totals.AmountDue, sale);
            }
        }
    }
}
