using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace concept_FabricaStore
{
    internal sealed class StockReceiptsForm : Form
    {
        private readonly Session session;
        private readonly long preferredSupplier;
        private readonly DataGridView history = CreateGrid();
        private DataTable receipts;

        internal bool StockChanged { get; private set; }

        internal StockReceiptsForm(Session session, long preferredSupplier)
        {
            RequireAccess(session);
            this.session = session;
            this.preferredSupplier = preferredSupplier;
            Text = "Приходные накладные";
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(640, 360);
            Size = new Size(820, 520);
            Font = new Font("Segoe UI", 10);
            FlowLayoutPanel actions = CreateActions();
            AddButton(actions, "Оформить приход", CreateReceipt);
            Button print = AddButton(actions, "Печать накладной…", PrintSelected);
            print.Enabled = false;
            history.SelectionChanged += (s, e) => print.Enabled = history.CurrentRow != null;
            history.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) PrintSelected(); };
            Controls.Add(history);
            Controls.Add(actions);
            Load += (s, e) => ReloadHistory();
        }

        internal static void RequireAccess(Session session)
        {
            if (!AccessRules.CanWrite(Listing.Suppliers, session))
                throw new UnauthorizedAccessException("Приходные накладные доступны администратору и товароведу.");
        }

        private void ReloadHistory(long selected = 0)
        {
            using (Database db = new Database())
            {
                DataTable updated = db.Query("SELECT Id AS `№`, ReceivedAt AS Дата, SupplierName AS Поставщик, EmployeeName AS Ответственный " +
                    "FROM stockreceipts ORDER BY ReceivedAt DESC, Id DESC");
                if (session.HidePersonalData)
                    foreach (DataRow row in updated.Rows)
                        row["Ответственный"] = Privacy.MaskName(Convert.ToString(row["Ответственный"]));
                history.DataSource = updated;
                if (receipts != null) receipts.Dispose();
                receipts = updated;
                history.Columns["№"].FillWeight = 28;
                history.Columns["Дата"].DefaultCellStyle.Format = "dd.MM.yyyy HH:mm";
                foreach (DataGridViewRow row in history.Rows)
                    if (Convert.ToInt64(row.Cells[0].Value) == selected)
                    {
                        history.CurrentCell = row.Cells[0];
                        break;
                    }
            }
        }

        private void CreateReceipt()
        {
            try
            {
                using (StockReceiptEntry entry = new StockReceiptEntry(session, preferredSupplier))
                {
                    if (entry.ShowDialog(this) != DialogResult.OK) return;
                    StockChanged = true;
                    ReloadHistory(entry.ReceiptId);
                }
            }
            catch (Exception error)
            {
                Messages.Failure(this, "Не удалось открыть форму прихода или обновить список накладных.", error, "Приходные накладные");
            }
        }

        private void PrintSelected()
        {
            if (history.CurrentRow == null) return;
            long id = Convert.ToInt64(history.CurrentRow.Cells[0].Value);
            try { PrintDocuments.StockReceipt(id, session).ShowPreview(this); }
            catch (Exception error) { Messages.Failure(this, "Не удалось открыть накладную для печати.", error, "Приходная накладная"); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && receipts != null) receipts.Dispose();
            base.Dispose(disposing);
        }

        internal static DataGridView CreateGrid()
        {
            return new DataGridView {
                Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, RowHeadersVisible = false,
                MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, BackgroundColor = Color.White
            };
        }

        internal static FlowLayoutPanel CreateActions()
        {
            return new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8) };
        }

        internal static Button AddButton(FlowLayoutPanel panel, string caption, Action click)
        {
            Button button = new Button { Text = caption, AutoSize = true };
            button.Click += (s, e) => click();
            panel.Controls.Add(button);
            return button;
        }
    }

    internal sealed class StockReceiptEntry : Form
    {
        internal sealed class Line
        {
            internal long FabricId { get; }
            internal decimal Meters { get; }
            internal decimal UnitCost { get; }

            internal Line(long fabricId, decimal meters, decimal unitCost)
            {
                FabricId = fabricId;
                Meters = meters;
                UnitCost = unitCost;
            }
        }

        private readonly Session session;
        private readonly ComboBox supplier = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340 };
        private readonly ComboBox fabric = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
        private readonly NumericUpDown meters = new NumericUpDown { DecimalPlaces = 2, Minimum = 0.01m, Maximum = 99999999.99m, Value = 1, Width = 95 };
        private readonly NumericUpDown cost = new NumericUpDown { DecimalPlaces = 2, Maximum = 99999999.99m, Width = 110 };
        private readonly DataGridView grid = StockReceiptsForm.CreateGrid();
        private readonly List<Line> lines = new List<Line>();
        private readonly DataTable suppliers;
        private DataTable fabrics;

        internal long ReceiptId { get; private set; }

        internal StockReceiptEntry(Session session, long preferredSupplier)
        {
            StockReceiptsForm.RequireAccess(session);
            this.session = session;
            using (Database db = new Database())
                suppliers = db.Query("SELECT idSuppliers AS Id, NameCompani AS Name FROM Suppliers ORDER BY NameCompani");

            Text = "Оформление прихода ткани";
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(810, 400);
            Size = new Size(970, 540);
            Font = new Font("Segoe UI", 10);

            FlowLayoutPanel supplierPanel = StockReceiptsForm.CreateActions();
            AddField(supplierPanel, "Поставщик", supplier);
            FlowLayoutPanel itemPanel = StockReceiptsForm.CreateActions();
            AddField(itemPanel, "Ткань", fabric);
            AddField(itemPanel, "Метры", meters);
            AddField(itemPanel, "Закупка, руб./м", cost);
            Button add = StockReceiptsForm.AddButton(itemPanel, "Добавить позицию", AddLine);
            add.Enabled = false;
            fabric.SelectedIndexChanged += (s, e) => add.Enabled = fabric.SelectedValue is int;

            FlowLayoutPanel footer = StockReceiptsForm.CreateActions();
            footer.Dock = DockStyle.Bottom;
            Button remove = StockReceiptsForm.AddButton(footer, "Убрать позицию", RemoveLine);
            Button save = StockReceiptsForm.AddButton(footer, "Провести приход", Save);
            Button cancel = StockReceiptsForm.AddButton(footer, "Закрыть", Close);
            remove.Enabled = save.Enabled = false;
            grid.SelectionChanged += (s, e) => remove.Enabled = grid.CurrentRow != null;
            grid.RowsAdded += (s, e) => save.Enabled = grid.Rows.Count > 0;
            grid.RowsRemoved += (s, e) => save.Enabled = grid.Rows.Count > 0;
            CancelButton = cancel;
            grid.Columns.Add("Fabric", "Ткань / цвет");
            grid.Columns.Add("Meters", "Метры");
            grid.Columns.Add("Cost", "Закупочная цена, руб./м");
            grid.Columns[0].FillWeight = 170;
            foreach (DataGridViewColumn column in grid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
            Controls.Add(grid);
            Controls.Add(footer);
            Controls.Add(itemPanel);
            Controls.Add(supplierPanel);

            Bind(supplier, suppliers);
            if (preferredSupplier > 0 && preferredSupplier <= int.MaxValue &&
                suppliers.Rows.Cast<DataRow>().Any(row => Convert.ToInt64(row[0]) == preferredSupplier))
                supplier.SelectedValue = (int)preferredSupplier;
            supplier.SelectedIndexChanged += (s, e) =>
            {
                try { LoadFabrics(); }
                catch (Exception error) { Messages.Failure(this, "Не удалось прочитать список тканей.", error, Text); }
            };
            Shown += (s, e) =>
            {
                try { LoadFabrics(); }
                catch (Exception error) { Messages.Failure(this, "Не удалось прочитать список тканей.", error, Text); }
            };
            FormClosing += (s, e) => e.Cancel = ReceiptId == 0 && lines.Count > 0 &&
                !Messages.Confirm(this, "Закрыть форму и сбросить введённые позиции?", Text);
        }

        private static void AddField(FlowLayoutPanel panel, string label, Control input)
        {
            panel.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(5, 7, 3, 0) });
            panel.Controls.Add(input);
        }

        private static void Bind(ComboBox combo, DataTable data)
        {
            combo.ValueMember = "Id";
            combo.DisplayMember = "Name";
            combo.DataSource = data;
        }

        private void LoadFabrics()
        {
            fabric.DataSource = null;
            if (fabrics != null) fabrics.Dispose();
            fabrics = null;
            if (supplier.SelectedValue == null) return;
            using (Database db = new Database())
                fabrics = db.Query("SELECT Id, CONCAT(Name, ' / ', Color) AS Name FROM fabrics WHERE Suppliers_idSuppliers = ? ORDER BY Name", supplier.SelectedValue);
            Bind(fabric, fabrics);
        }

        private void AddLine()
        {
            if (fabric.SelectedValue == null) return;
            long id = Convert.ToInt64(fabric.SelectedValue);
            if (lines.Any(line => line.FabricId == id))
            {
                Messages.Warning(this, "Эта ткань уже добавлена. Чтобы изменить количество или цену, уберите строку и добавьте её снова.", Text);
                return;
            }
            lines.Add(new Line(id, meters.Value, cost.Value));
            grid.Rows.Add(fabric.Text, meters.Value.ToString("N2"), cost.Value.ToString("N2"));
            supplier.Enabled = false;
        }

        private void RemoveLine()
        {
            if (grid.CurrentRow == null) return;
            int index = grid.CurrentRow.Index;
            lines.RemoveAt(index);
            grid.Rows.RemoveAt(index);
            supplier.Enabled = lines.Count == 0;
        }

        private void Save()
        {
            if (lines.Count == 0 || supplier.SelectedValue == null) return;
            try
            {
                ReceiptId = RecordReceipt(session, Convert.ToInt64(supplier.SelectedValue), lines);
                DialogResult = DialogResult.OK;
            }
            catch (Exception error) { Messages.Failure(this, "Не удалось провести приход ткани.", error, Text); }
        }

        internal static long RecordReceipt(Session session, long supplierId, IReadOnlyCollection<Line> items)
        {
            StockReceiptsForm.RequireAccess(session);
            if (items.Count == 0 || items.GroupBy(line => line.FabricId).Any(group => group.Count() > 1) ||
                items.Any(line => line.Meters <= 0 || line.UnitCost < 0 || Math.Round(line.Meters, 2) != line.Meters || Math.Round(line.UnitCost, 2) != line.UnitCost))
                throw new InputException("Укажите ткани без повторов, положительный метраж и закупочные цены с точностью до двух знаков.");

            using (Database db = new Database())
            {
                db.BeginTransaction();
                try
                {
                    using (DataTable supplier = db.Query("SELECT NameCompani FROM Suppliers WHERE idSuppliers = ? FOR SHARE", supplierId))
                    {
                        if (supplier.Rows.Count == 0) throw new InputException("Поставщик удалён. Откройте форму прихода заново.");
                        db.Execute("INSERT INTO stockreceipts(ReceivedAt, SupplierName, EmployeeName) VALUES (?, ?, ?)",
                            DateTime.Now, Convert.ToString(supplier.Rows[0][0]), session.FullName);
                    }
                    long receipt = db.Scalar("SELECT LAST_INSERT_ID()");
                    foreach (Line line in items.OrderBy(item => item.FabricId))
                    {
                        using (DataTable fabric = db.Query("SELECT Name, Color, Quantity FROM fabrics WHERE Id = ? AND Suppliers_idSuppliers = ? FOR UPDATE",
                            line.FabricId, supplierId))
                        {
                            if (fabric.Rows.Count == 0) throw new InputException("Ткань удалена или её поставщик изменился. Откройте форму прихода заново.");
                            DataRow row = fabric.Rows[0];
                            if (Convert.ToDecimal(row["Quantity"]) + line.Meters > 99999999.99m)
                                throw new InputException("Новый остаток ткани превышает допустимый предел: " + row["Name"] + ".");
                            db.Execute("INSERT INTO stockreceiptitems(ReceiptId, FabricName, Color, Meters, UnitCost) VALUES (?, ?, ?, ?, ?)",
                                receipt, row["Name"], row["Color"], line.Meters, line.UnitCost);
                        }
                        db.Execute("UPDATE fabrics SET Quantity = Quantity + ? WHERE Id = ?", line.Meters, line.FabricId);
                    }
                    db.Commit();
                    return receipt;
                }
                catch { db.Rollback(); throw; }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (suppliers != null) suppliers.Dispose();
                if (fabrics != null) fabrics.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
