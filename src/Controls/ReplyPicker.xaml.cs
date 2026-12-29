using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using M365Offboarder.Core;

namespace M365Offboarder.Controls
{
    /// One template in the drop-down. A screen reader says what ToString returns.
    public class ReplyChoice
    {
        public string Id { get; private set; }
        public string Name { get; private set; }
        public bool IsDefault { get; private set; }
        public ReplyChoice(ReplyTemplate t, ClientProfile p) { Id = t.Id; Name = t.Name; IsDefault = t.Id == p.DefaultReplyId; }
        public override string ToString() { return Name + (IsDefault ? ", default" : ""); }
    }

    /// The templates of one client as a drop-down, with the button to edit them. Used on the Steps screen and in the client editor.
    public partial class ReplyPicker : UserControl
    {
        public static readonly DependencyProperty ClientProperty = DependencyProperty.Register("Client", typeof(ClientProfile), typeof(ReplyPicker), new PropertyMetadata(null, OnClientChanged));
        public static readonly DependencyProperty ChosenIdProperty = DependencyProperty.Register("ChosenId", typeof(string), typeof(ReplyPicker),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnChosenIdChanged));
        public ClientProfile Client { get { return (ClientProfile)GetValue(ClientProperty); } set { SetValue(ClientProperty, value); } }
        public string ChosenId { get { return (string)GetValue(ChosenIdProperty); } set { SetValue(ChosenIdProperty, value); } }

        public event EventHandler Edit;
        public event EventHandler Chosen;           // by the technician, not by code

        private const double MinRow = 290;
        private bool _filling;

        public ReplyPicker()
        {
            InitializeComponent();
            Resources["RowWidth"] = MinRow;
        }

        private static void OnClientChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) { ((ReplyPicker)d).Refresh(); }
        private static void OnChosenIdChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) { ((ReplyPicker)d).ShowChosen(); }

        /// Also for when the templates inside Client changed.
        public void Refresh()
        {
            ClientProfile p = Client;
            _filling = true;
            Box.ItemsSource = p == null || p.ReplyTemplates == null ? new List<ReplyChoice>() : p.ReplyTemplates.Select(t => new ReplyChoice(t, p)).ToList();
            _filling = false;
            EditButton.IsEnabled = p != null;
            ShowChosen();
        }

        /// Leaves the list alone, because this also runs while the technician is choosing from it.
        private void ShowChosen()
        {
            List<ReplyChoice> all = Box.Items.Cast<ReplyChoice>().ToList();
            ReplyChoice chosen = all.FirstOrDefault(c => c.Id == ChosenId) ?? all.FirstOrDefault(c => c.IsDefault);
            bool was = _filling;
            _filling = true;
            if (Box.SelectedItem != chosen) Box.SelectedItem = chosen;
            _filling = was;
            Box.ToolTip = chosen != null && chosen.Name.Length > 20 ? chosen.Name : null;           // it may be cut off
        }

        private void OnChosen(object sender, SelectionChangedEventArgs e)
        {
            ReplyChoice c = Box.SelectedItem as ReplyChoice;
            if (_filling || c == null) return;
            ChosenId = c.Id;
            EventHandler h = Chosen; if (h != null) h(this, EventArgs.Empty);
        }

        private void OnEdit(object sender, RoutedEventArgs e) { EventHandler h = Edit; if (h != null) h(this, EventArgs.Empty); }

        /// Long names wrap in the open list instead of making it wider than the settings around it.
        private void OnSized(object sender, SizeChangedEventArgs e) { Resources["RowWidth"] = Math.Max(MinRow, Box.ActualWidth - 30); }

        /// A drop-down that has the focus changes its choice under the mouse wheel. Scrolling the page must never change what gets sent.
        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            UIElement around = Parent as UIElement ?? System.Windows.Media.VisualTreeHelper.GetParent(this) as UIElement;
            if (Box.IsDropDownOpen || around == null) return;
            e.Handled = true;
            around.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = this });
        }
    }
}
