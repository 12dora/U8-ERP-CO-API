using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    public abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void Changed(params string[] names)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler == null)
            {
                return;
            }
            foreach (string name in names)
            {
                handler(this, new PropertyChangedEventArgs(name));
            }
        }

        protected bool Set<T>(ref T field, T value, string name)
        {
            if (Equals(field, value))
            {
                return false;
            }
            field = value;
            Changed(name);
            return true;
        }
    }

    public sealed class Command : ICommand
    {
        readonly Action<object> _run;
        readonly Func<bool> _can;

        public Command(Action run)
            : this(run, null)
        {
        }

        public Command(Action run, Func<bool> can)
        {
            _run = delegate(object parameter) { run(); };
            _can = can;
        }

        Command(Action<object> run)
        {
            _run = run;
        }

        /// <summary>按钮的 CommandParameter 作为参数。</summary>
        public static Command With(Action<object> run)
        {
            return new Command(run);
        }

        public event EventHandler CanExecuteChanged
        {
            add { CommandManager.RequerySuggested += value; }
            remove { CommandManager.RequerySuggested -= value; }
        }

        public bool CanExecute(object parameter)
        {
            return _can == null || _can();
        }

        public void Execute(object parameter)
        {
            _run(parameter);
        }
    }

    /// <summary>在哪里执行外部命令。程序用后台线程；画示例图时直接执行。</summary>
    public interface IJobs
    {
        Task<T> Run<T>(Func<T> work);
    }

    public sealed class ThreadJobs : IJobs
    {
        public Task<T> Run<T>(Func<T> work)
        {
            return Task.Run(work);
        }
    }
}
