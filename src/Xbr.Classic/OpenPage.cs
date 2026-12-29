using System;
using System.Linq;
using System.Windows.Forms;

namespace HslCommunicationDemo
{
    // Only forms from FormPanelLeft's existing tree are selectable from the command line.
    public partial class FormMain
    {
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            var args = Environment.GetCommandLineArgs();
            if (args.Length != 3 || args[1] != "--page") return;
            BeginInvoke(new Action(() =>
            {
                try
                {
                    if (!panelLeft.OpenCatalogPage(args[2]))
                        MessageBox.Show(this, "当前示例版本没有此设备页。", Text);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.GetBaseException().Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }));
        }
    }
}

namespace HslCommunicationDemo.DemoControl
{
    public partial class FormPanelLeft
    {
        internal bool OpenCatalogPage(string formName)
        {
            var node = nodeCollection.SelectMany(group => group.Nodes.Cast<TreeNode>())
                .FirstOrDefault(item => item.Tag is Type type && type.Name == formName);
            if (node == null) return false;
            treeView1.SelectedNode = node;
            node.EnsureVisible();
            RenderTreeNode(node);
            return true;
        }
    }
}
