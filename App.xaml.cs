namespace Steve;

public partial class App : System.Windows.Application
{
    private Mutex? instance;

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        instance = new Mutex(true, @"Local\Steve.DynamicIsland", out var first);
        if (!first)
        {
            if (!e.Args.Contains("--startup", StringComparer.OrdinalIgnoreCase))
                System.Windows.MessageBox.Show(
                    "A Steve já está aberta. Para trocar de versão, clique com o botão direito na ilha, escolha Sair da Steve e abra o executável novamente.",
                    "Steve", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            Shutdown();
            return;
        }
        base.OnStartup(e);
    }

    protected override void OnExit(System.Windows.ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
