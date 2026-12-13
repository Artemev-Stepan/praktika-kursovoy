using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Drawing.Printing;
using System.Linq;
using System.Windows.Forms;

namespace concept_FabricaStore
{
    internal sealed class PrintDocuments
    {
        internal string Title { get; }
        internal string[] Details { get; }
        internal string[] Totals { get; }
        internal string[][] Lines { get; }

        private PrintDocuments(string title, string[] details, string[][] lines, string[] totals)
        {
            Title = title;
            Details = details;
            Lines = lines;
            Totals = totals;
        }

        internal static PrintDocuments SaleReceipt(long id, Session session)
        {
            using (Database db = new Database())
            {
                db.BeginTransaction();
                using (DataTable order = SaleTotals.ReadOrder(db, id, session))
                using (DataTable items = db.Query("SELECT f.Name, f.Color, i.Meters, i.PricePerMeter, i.Sum " +
                    "FROM saleitems i JOIN fabrics f ON f.Id = i.FabricId WHERE i.SaleId = ? ORDER BY i.Id", id))
                {
                    if (items.Rows.Count == 0) throw new InputException("Добавьте хотя бы одну позицию, чтобы напечатать чек.");
                    DataRow header = order.Rows[0];
                    SaleTotals totals = SaleTotals.FromOrder(header);
                    string[] details = {
                        "Магазин тканей  •  " + Convert.ToDateTime(header["SaleDate"]).ToString("dd.MM.yyyy HH:mm"),
                        "Покупатель: " + DisplayName(header["CustomerName"], session),
                        "Сотрудник: " + DisplayName(header["FullName"], session)
                    };
                    string[] footer = {
                        $"Всего ткани: {totals.Meters:N2} м",
                        $"Сумма до скидки: {totals.Subtotal:N2} руб.",
                        $"Скидка {totals.DiscountPercent}%: {totals.DiscountAmount:N2} руб.",
                        $"Итого к оплате: {totals.AmountDue:N2} руб."
                    };
                    string[][] lines = FormatLines(items, false);
                    db.Commit();
                    return new PrintDocuments("Товарный чек №" + id, details, lines, footer);
                }
            }
        }

        internal static PrintDocuments StockReceipt(long id, Session session)
        {
            StockReceiptsForm.RequireAccess(session);
            using (Database db = new Database())
            using (DataTable receipt = db.Query("SELECT ReceivedAt, SupplierName, EmployeeName FROM stockreceipts WHERE Id = ?", id))
            using (DataTable items = db.Query("SELECT FabricName, Color, Meters, UnitCost FROM stockreceiptitems WHERE ReceiptId = ? ORDER BY Id", id))
            {
                if (receipt.Rows.Count == 0) throw new InputException("Приходная накладная не найдена.");
                DataRow header = receipt.Rows[0];
                string[] details = {
                    "Дата: " + Convert.ToDateTime(header["ReceivedAt"]).ToString("dd.MM.yyyy HH:mm"),
                    "Поставщик: " + Convert.ToString(header["SupplierName"]),
                    "Получатель: Магазин тканей",
                    "Ответственный: " + DisplayName(header["EmployeeName"], session)
                };
                decimal meters = items.Rows.Cast<DataRow>().Sum(item => Convert.ToDecimal(item[2]));
                decimal total = items.Rows.Cast<DataRow>().Sum(item => LineAmount(item));
                string[] footer = {
                    $"Всего принято: {meters:N2} м     На сумму: {total:N2} руб.",
                    "Сдал ____________________    Принял ____________________"
                };
                return new PrintDocuments("Приходная накладная №" + id, details, FormatLines(items, true), footer);
            }
        }

        private static string DisplayName(object value, Session session)
        {
            string name = Convert.ToString(value);
            return session.HidePersonalData ? Privacy.MaskName(name) : name;
        }

        private static decimal LineAmount(DataRow item)
        {
            return Math.Round(Convert.ToDecimal(item[2]) * Convert.ToDecimal(item[3]), 2, MidpointRounding.AwayFromZero);
        }

        private static string[][] FormatLines(DataTable items, bool incoming)
        {
            return items.Rows.Cast<DataRow>().Select(item => new[] {
                Convert.ToString(item[0]) + " / " + Convert.ToString(item[1]),
                Convert.ToDecimal(item[2]).ToString("N2"),
                Convert.ToDecimal(item[3]).ToString("N2"),
                (incoming ? LineAmount(item) : Convert.ToDecimal(item[4])).ToString("N2")
            }).ToArray();
        }

        internal void ShowPreview(IWin32Window owner)
        {
            int nextLine = 0;
            int page = 0;
            using (PrintDocument document = new PrintDocument { DocumentName = Title })
            using (PrintPreviewDialog preview = new PrintPreviewDialog { Document = document, Width = 1000, Height = 760, UseAntiAlias = true, Text = Title })
            {
                if (!document.PrinterSettings.IsValid)
                    throw new InputException("Выберите принтер по умолчанию в Windows (например, Microsoft Print to PDF).");
                document.DefaultPageSettings.Margins = new Margins(55, 55, 55, 55);
                document.BeginPrint += (sender, args) => { nextLine = 0; page = 0; };
                document.PrintPage += (sender, args) =>
                    args.HasMorePages = DrawPage(args.Graphics, args.MarginBounds, ++page, ref nextLine);
                preview.ShowDialog(owner);
            }
        }

        internal bool DrawPage(Graphics graphics, Rectangle bounds, int page, ref int nextLine)
        {
            using (Font title = new Font("Segoe UI", 17, FontStyle.Bold))
            using (Font body = new Font("Segoe UI", 10))
            using (Font bold = new Font(body, FontStyle.Bold))
            using (StringFormat right = new StringFormat { Alignment = StringAlignment.Far })
            {
                float left = bounds.Left;
                float width = bounds.Width;
                float y = bounds.Top;
                float bottom = bounds.Bottom - 30;
                if (width < 380 || bounds.Height < 330)
                    throw new InvalidOperationException("Для печати выберите бумагу формата A4 или сопоставимого размера.");

                graphics.DrawString(Title, title, Brushes.Black, left, y);
                y += 40;
                foreach (string detail in Details)
                {
                    graphics.DrawString(detail, body, Brushes.Black, new RectangleF(left, y, width, bottom - y));
                    y += graphics.MeasureString(detail, body, (int)width).Height + 4;
                }
                y += 14;
                float[] widths = { width * 0.50f, width * 0.12f, width * 0.18f, width * 0.20f };
                bool hasLines = nextLine < Lines.Length;
                if (hasLines)
                {
                    DrawRow(graphics, new[] { "Ткань / цвет", "Метры", "Цена, руб.", "Сумма, руб." }, bold, right, widths, left, y, 23);
                    y += 23;
                    int firstLine = nextLine;
                    while (nextLine < Lines.Length)
                    {
                        float height = Math.Max(23, graphics.MeasureString(Lines[nextLine][0], body, (int)widths[0] - 12).Height + 6);
                        if (y + height > bottom) break;
                        DrawRow(graphics, Lines[nextLine++], body, right, widths, left, y, height);
                        y += height;
                    }
                    if (nextLine == firstLine)
                        throw new InvalidOperationException("Строка документа не помещается на выбранной странице.");
                }

                float footerHeight = Totals.Sum(line => graphics.MeasureString(line, bold, (int)width).Height + 5);
                bool more = nextLine < Lines.Length || y + 14 + footerHeight > bottom;
                if (!more)
                {
                    y += 14;
                    foreach (string line in Totals)
                    {
                        graphics.DrawString(line, bold, Brushes.Black, new RectangleF(left, y, width, bottom - y));
                        y += graphics.MeasureString(line, bold, (int)width).Height + 5;
                    }
                }
                else if (!hasLines)
                    throw new InvalidOperationException("Итог документа не помещается на выбранной странице.");

                graphics.DrawString("Стр. " + page, body, Brushes.DimGray, new RectangleF(left, bottom + 8, width, 22), right);
                return more;
            }
        }

        private static void DrawRow(Graphics graphics, string[] cells, Font font, StringFormat right, float[] widths, float x, float y, float height)
        {
            for (int i = 0; i < cells.Length; i++)
            {
                RectangleF cell = new RectangleF(x + 4, y + 3, widths[i] - 12, height - 3);
                graphics.DrawString(cells[i], font, Brushes.Black, cell, i == 0 ? StringFormat.GenericDefault : right);
                x += widths[i];
            }
            graphics.DrawLine(Pens.LightGray, x - widths.Sum(), y + height, x, y + height);
        }
    }
}
