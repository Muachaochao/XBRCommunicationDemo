using System;
using System.Linq;
using System.Text;
using System.Windows.Forms;

internal static partial class PublishedFormRunner
{
    private static void DriveCipBrowser(Form form, int port)
    {
        void Output(string value) => Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)));
        string Field(string name) => Child<TextBox>(form, name).Text;
        var tree = Child<TreeView>(form, "treeView1");
        var grid = Child<DataGridView>(form, "dataGridView1");
        void Select(string name)
        {
            var node = name.Length == 0 ? tree.Nodes[0] : tree.Nodes.Find(name, true).Single();
            node.EnsureVisible();
            tree.SelectedNode = node;
            Application.DoEvents();
        }
        void Snapshot(string path)
        {
            Output(path + "|" + Field("textBox4") + "|" + grid.Rows.Count);
            foreach (DataGridViewRow row in grid.Rows)
                Output(string.Join("|", new[] { 0, 2, 3, 4, 5 }.Select(i => Convert.ToString(row.Cells[i].Value))));
        }
        Console.WriteLine("PRESET " + string.Join("\t", Field("textBox2"), Field("textBox15"),
            Field("textBox16").Length, Field("textBox_regex").Length, tree.Nodes[0].Text,
            string.Join(",", grid.Columns.Cast<DataGridViewColumn>().Select(x => x.HeaderText))));
        Set(form, "textBox_ip", "127.0.0.1");
        Set(form, "textBox2", port.ToString());
        Press(form, "button1");
        if (tree.Nodes[0].Nodes.Count != 20) throw new InvalidOperationException("Missing CIP roots");
        Output(string.Join(",", tree.Nodes[0].Nodes.Cast<TreeNode>().Select(n => n.Name)));
        Select("");
        Press(form, "button4");
        Snapshot("Values");
        foreach (string path in new[] { "TEST", "TIMER1", "COUNT", "peifangs", "peifangs.Stages[1]", "Program:MainProgram.SCL_01" })
        {
            Select(path);
            Press(form, "button4");
            Snapshot(path);
        }
        Set(form, "textBox_regex", "^(TEST|TIMER1)$");
        Press(form, "button3");
        Output(grid.Rows.Count + "|" + string.Join(",", tree.Nodes[0].Nodes.Cast<TreeNode>().Select(n => n.Name)));
        Press(form, "button2");
    }
}
