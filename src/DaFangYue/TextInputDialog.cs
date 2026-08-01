using System;
using System.Windows;
using System.Windows.Controls;

namespace DaFangYue;

public partial class TextInputDialog : Window
{
	public string Value => ValueTextBox.Text.Trim();

	public TextInputDialog(string title, string prompt, string value = "")
	{
		InitializeComponent();
		Title = title;
		PromptTextBlock.Text = prompt;
		ValueTextBox.Text = value;
		ValueTextBox.SelectAll();
		Loaded += (_, _) => { ValueTextBox.Focus(); };
	}

	private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;
	private void SaveButton_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
