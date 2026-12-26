using KouAppleManager.ViewModels;

namespace KouAppleManager.Tests;

[TestClass]
public sealed class BackupNavigationTests
{
    [TestMethod]
    public void BackupNavigation_SelectsDedicatedPageWithoutDeviceCalls()
    {
        using var viewModel = new MainViewModel();
        var backup = viewModel.Navigation.Single(item => item.IsBackup);

        viewModel.SelectedNavigation = backup;

        Assert.AreEqual(backup, viewModel.SelectedNavigation);
        Assert.IsTrue(viewModel.IsBackupPage);
        Assert.IsFalse(viewModel.IsDevicePage);
        Assert.IsFalse(viewModel.IsResourcePage);
        Assert.AreEqual("备份", viewModel.PageTitle);
        Assert.IsFalse(string.IsNullOrWhiteSpace(viewModel.BackupDirectory));
        Assert.IsFalse(viewModel.BackupCommand.CanExecute(null));
    }
}
