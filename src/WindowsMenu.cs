#if DAGAMI_CLI
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DevProxyApp {
 internal static class WindowsMenu {
  sealed class Item {
   internal readonly string Name;
   internal readonly Action Choose;
   internal Item(string name,Action choose){Name=name;Choose=choose;}
  }

  internal static int Run() {
   if(!FirstRunNotice.Accepted) {
    Console.WriteLine(FirstRunNotice.Message);
    Console.WriteLine("Условия можно принять в пункте 8.");
   }
   Menu(Brand.Name+" · Windows CLI · "+Brand.ReleaseTag+" · DagamiCli.exe","Выход",
    new Item("Приложения",Applications),
    new Item("Подключение",Connection),
    new Item("DNS",Dns),
    new Item("Журнал",Journal),
    new Item("Диагностика",Diagnostics),
    new Item("Замер DNS",()=>Command("dns","benchmark")),
    new Item("Восстановление",Recovery),
    new Item("Условия использования",Terms),
    new Item("Проверить доступ к сервису",()=>Services("Проверка HTTPS",service=>Command("check",service))));
   return 0;
  }

  static void Applications() {
   while(true) {
    var installed=ProxyEngine.ScanAllTargets().Where(app=>app.IsInstalled).ToArray();
    var choices=new[]{"Добавить приложение по пути"}.Concat(installed.Select(app=>app.DisplayName)).ToArray();
    int selection=ReadChoice("Приложения","Назад",choices);
    if(selection<=0)return;
    if(selection==1)RegisterApplication();else Application(installed[selection-2]);
   }
  }

  static void RegisterApplication() {
   WindowsCli.RequireTerms(true);
   Console.Write("Путь к EXE, CMD, BAT или PS1: ");
   string path=Console.ReadLine();
   if(string.IsNullOrWhiteSpace(path))return;
   path=Path.GetFullPath(path.Trim().Trim('"'));
   Console.Write("Название (Enter — имя файла): ");
   string name=Console.ReadLine();
   if(name==null)return;
   WindowsCli.ChangeProfile(()=>{
    var existing=ApplicationDiscovery.FindByExecutable(ProxyEngine.ScanAllTargets(),path);
    if(existing!=null){Console.WriteLine("Приложение уже в списке: "+existing.DisplayName);return;}
    var target=ApplicationRuntime.Register(ConfigManager.Instance,path,name);
    Console.WriteLine("Добавлено: "+target.DisplayName);
   });
  }

  static void Application(AppTarget app) {
   Menu(app.DisplayName,"Назад",
    new Item("Запустить через Dagami",()=>{
     var command=new List<string>{"run",app.Id};
     if(NativeCliApps.IsConsoleTarget(app)) {
      Console.Write("Аргументы запуска (Enter — без аргументов): ");
      string line=Console.ReadLine();
      if(line==null)return;
      command.Add("--");
      command.AddRange(NativeCliApps.SplitArguments(line));
     }
     Command(command.ToArray());
    }),
    new Item("Проверить приложение и настройки запуска",()=>Command("doctor",app.Id)),
    new Item("Показать план подготовки",()=>Command("patch",app.Id,"--dry-run")),
    new Item("Настроить обычный запуск через Dagami",()=>{
     if(Confirm("Применить изменения запуска?"))Command("patch",app.Id);
    }),
    new Item("Вернуть обычный запуск",()=>{
     if(Confirm("Восстановить исходные файлы и настройки запуска?"))Command("unpatch",app.Id);
    }));
  }

  static void Connection() {
   Menu("Подключение","Назад",
    new Item("Автоматически подобрать подключение",()=>Services("Подобрать для сервиса",service=>{
     bool allowPublic=Confirm("Включить публичные прокси в поиск?");
     bool apply=Confirm("Сохранить найденный маршрут для приложений?");
     var args=new List<string>{"auto",service};
     if(allowPublic)args.Add("--public");
     if(apply)args.Add("--apply");
     Command(args.ToArray());
    })),
    new Item("Текущее подключение",()=>Command("proxy","status")),
    new Item("Свой прокси",()=>Command("proxy","set")),
    new Item("Найти публичный прокси",()=>Services("Проверить для сервиса",WindowsCli.FindPublic)),
    new Item("Прокси Dagami по ключу",()=>Command("proxy","select","key")),
    new Item("Приватные прокси Dagami",()=>Command("proxy","select","paid")),
    new Item("Привязать ключ прокси",()=>Command("activate")),
    new Item("Прямое подключение / VPN",()=>Command("proxy","select","direct")),
    new Item("Запустить локальный HTTP-мост",()=>Command("bridge")),
    new Item("Включить прокси Windows до Ctrl+C",()=>Command("bridge","--windows-proxy")),
    new Item("Проверить доступ через текущий маршрут",()=>Services("Проверка HTTPS",service=>Command("check",service))));
  }

  static void Dns() {
   Menu("DNS","Назад",
    new Item("Состояние DNS Windows",()=>Command("dns","status")),
    new Item("Выбрать DNS из каталога",()=>DnsCatalogueMenu(false)),
    new Item("Обновить каталог и выбрать DNS",()=>DnsCatalogueMenu(true)),
    new Item("Указать свой DNS / DoH / DoT",()=>{
     Console.Write("Адрес DNS: ");
     string address=Console.ReadLine();
     if(!string.IsNullOrWhiteSpace(address))Command("dns","set",address);
    }),
    new Item("Выключить DNS для запускаемых приложений",()=>Command("dns","off")),
    new Item("Включить шифрованный DNS Windows",()=>{
     if(Confirm("Применить DNS для доменов приложений Windows?"))Command("dns","enable");
    }),
    new Item("Восстановить DNS Windows",()=>{
     if(Confirm("Восстановить прежние настройки DNS Windows?"))Command("dns","restore");
    }));
  }

  static void DnsCatalogueMenu(bool refresh) {
   DnsProviders.Initialize(null,false);
   if(refresh) {
    WindowsCli.RequireTerms(true);
    Console.WriteLine("Обновляем каталог DNS…");
    DnsProviders.RefreshSharedCatalogue();
   }
   Console.WriteLine(DnsCatalogue.Status);
   var providers=DnsCatalogue.PublishedOptions();
   if(providers.Length==0){Console.WriteLine("Каталог пока пуст.");return;}
   Menu("Каталог DNS","Назад",providers.Select(provider=>new Item(
    provider.Name+" · "+(provider.Url.StartsWith("tls://",StringComparison.Ordinal)?"DoT":"DoH")+
     (provider.Addresses.Length==0?" · нет проверенных адресов":""),
    ()=>{
     if(provider.Addresses.Length==0){Console.WriteLine("Для этого провайдера пока нет проверенного адреса.");return;}
     Command("dns","set",provider.Url);
    })).ToArray());
  }

  static void Journal() {
   Menu("Журнал","Назад",
    new Item("Показать путь к журналу",()=>Command("logs")),
    new Item("Показать последние записи",()=>{
     foreach(string line in BugReports.ReadLogs(Logger.LogFilePath).Split('\n').Reverse().Take(30).Reverse())
      Console.WriteLine(line.TrimEnd('\r'));
    }));
  }

  static void Diagnostics() {
   Menu("Диагностика","Назад",
    new Item("Состояние приложения",()=>Command("doctor")),
    new Item("Проверить вход и API Antigravity",()=>Command("diagnose","login")),
    new Item("Разобрать сохранённый отчёт",()=>{
     Console.Write("Путь к файлу отчёта: ");
     string path=Console.ReadLine();
     if(!string.IsNullOrWhiteSpace(path))Command("diagnose","error",path.Trim().Trim('"'));
    }),
    new Item("Проверить наличие обновлений",()=>Command("update","check")));
  }

  static void Recovery() {
   Menu("Восстановление","Назад",
    new Item("Показать план восстановления",()=>Command("recover","--dry-run")),
    new Item("Восстановить настройки Dagami",()=>{
     if(Confirm("Вернуть исходный запуск приложений и настройки сети Dagami?"))Command("recover","--apply");
    }));
  }

  static void Terms() {
   Command("terms");
   if(!FirstRunNotice.Accepted&&Confirm("Принять условия использования?"))Command("terms","accept");
  }

  static void Services(string title,Action<string> choose) {
   int index=ReadChoice(title,"Назад",AutomaticAiRoute.Services);
   if(index>0)choose(AutomaticAiRoute.Services[index-1]);
  }

  static bool Confirm(string question) {return ReadChoice(question,"Нет",new[]{"Да"})==1;}

  static void Command(params string[] args) {
   Environment.ExitCode=0;
   try {
    if(!NativeCli.HandleCommand(args,true))throw new InvalidOperationException("Команда меню недоступна.");
    if(Environment.ExitCode!=0)Console.WriteLine("Код завершения: "+Environment.ExitCode);
   } finally {Environment.ExitCode=0;}
  }

  static void Menu(string title,string back,params Item[] items) {
   string[] choices=Array.ConvertAll(items,item=>item.Name);
   while(true) {
    if(back=="Выход")WindowsCli.Status();
    int index=ReadChoice(title,back,choices);
    if(index<=0)return;
    try {items[index-1].Choose();}
    catch(OperationCanceledException){Console.WriteLine("Операция отменена.");}
    catch(Exception error){Console.Error.WriteLine(BugReports.Clean(error.Message));}
   }
  }

  static int ReadChoice(string title,string back,string[] choices) {
   Console.WriteLine();
   Console.WriteLine(title);
   for(int i=0;i<choices.Length;i++)Console.WriteLine((i+1)+" - "+choices[i]);
   Console.WriteLine("0 - "+back);
   while(true) {
    Console.Write("Выбор: ");
    string input=Console.ReadLine();
    int index;
    if(input==null)return -1;
    if(int.TryParse(input,out index)&&index>=0&&index<=choices.Length)return index;
    Console.WriteLine("Введите номер от 0 до "+choices.Length+".");
   }
  }
 }
}
#endif
