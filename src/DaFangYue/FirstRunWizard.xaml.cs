using System.Windows;

namespace DaFangYue;

/// <summary>
/// 首次使用向导
/// </summary>
public partial class FirstRunWizard : Window
{
    private int _currentStep = 1;
    private const int TotalSteps = 4;

    public bool AgreedToTerms { get; private set; }

    public FirstRunWizard()
    {
        InitializeComponent();
        VersionTitleTextBlock.Text = $"豆包/DOLA多开管理器 v{AppVersionInfo.Current}";
        UpdateUI();
    }

    private void UpdateUI()
    {
        // 隐藏所有步骤
        Step1.Visibility = Visibility.Collapsed;
        Step2.Visibility = Visibility.Collapsed;
        Step3.Visibility = Visibility.Collapsed;
        Step4.Visibility = Visibility.Collapsed;

        // 显示当前步骤
        switch (_currentStep)
        {
            case 1: Step1.Visibility = Visibility.Visible; break;
            case 2: Step2.Visibility = Visibility.Visible; break;
            case 3: Step3.Visibility = Visibility.Visible; break;
            case 4: Step4.Visibility = Visibility.Visible; break;
        }

        // 更新按钮状态
        PrevButton.Visibility = _currentStep > 1 ? Visibility.Visible : Visibility.Collapsed;
        
        if (_currentStep >= TotalSteps)
        {
            NextButton.Visibility = Visibility.Collapsed;
            FinishButton.Visibility = Visibility.Visible;
        }
        else
        {
            NextButton.Visibility = Visibility.Visible;
            FinishButton.Visibility = Visibility.Collapsed;
        }
    }

    private void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentStep < TotalSteps)
        {
            _currentStep++;
            UpdateUI();
        }
    }

    private void PrevButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentStep > 1)
        {
            _currentStep--;
            UpdateUI();
        }
    }

    private void FinishButton_Click(object sender, RoutedEventArgs e)
    {
        if (AgreeCheckBox.IsChecked != true)
        {
            MessageBox.Show("请阅读并同意免责声明后才能继续使用。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        AgreedToTerms = true;
        DialogResult = true;
        Close();
    }
}
