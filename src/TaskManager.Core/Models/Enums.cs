namespace TaskManager.Core.Models;

public enum AppLanguage
{
    Russian = 0,
    English = 1
}

public enum IconDesign
{
    Pulse,
    Orbit,
    Peaks,
    Gauge,
    Layers
}

public enum UpdateSpeed
{
    High = 0,      // 500 ms (2 Hz)
    Normal = 1,    // 2000 ms (Windows 7 SetTimer(2000) canonical default)
    Low = 2,       // 4000 ms
    Paused = 3     // Frozen timer
}

public enum AppWindowStatus
{
    Running = 0,
    NotResponding = 1
}

public enum ProcessPriorityLevel
{
    Realtime = 0,
    High = 1,
    AboveNormal = 2,
    Normal = 3,
    BelowNormal = 4,
    Low = 5
}

public enum UacVirtualizationState
{
    NotApplicable = 0,
    Enabled = 1,
    Disabled = 2,
    NotAllowed = 3
}

public enum DepState
{
    NotApplicable = 0,
    Enabled = 1,
    Disabled = 2
}

public enum ServiceRunStatus
{
    Stopped = 0,
    Running = 1,
    Paused = 2,
    StartPending = 3,
    StopPending = 4,
    Unknown = 5
}

public enum WindowArrangeMode
{
    TileHorizontally = 0,
    TileVertically = 1,
    Cascade = 2,
    Minimize = 3,
    Maximize = 4,
    BringToFront = 5
}

/// <summary>
/// Stable process column identifiers, independent of display order.
/// </summary>
public enum ProcessColumnId
{
    ImageName = 1,            // 1. Имя образа (Pinned, Default)
    Pid = 2,                  // 2. ИД процесса (PID)
    UserName = 3,             // 3. Имя пользователя (Default)
    SessionId = 4,            // 4. Код сеанса
    CpuUsage = 5,             // 5. ЦП (Default)
    CpuTime = 6,              // 6. Время ЦП
    WorkingSet = 7,           // 7. Память — рабочий набор
    PeakWorkingSet = 8,       // 8. Память — пиковый рабочий набор
    WorkingSetDelta = 9,      // 9. Память — дельта рабочего набора
    PrivateWorkingSet = 10,   // 10. Память — частный рабочий набор (Default)
    CommitSize = 11,          // 11. Память — выделенная память
    PagedPool = 12,           // 12. Память — выгружаемый пул
    NonPagedPool = 13,        // 13. Память — невыгружаемый пул
    PageFaults = 14,          // 14. Ошибок страницы
    PageFaultsDelta = 15,     // 15. Изменение числа ошибок страницы
    BasePriority = 16,        // 16. Базовый приоритет
    Handles = 17,             // 17. Дескрипторы
    Threads = 18,             // 18. Потоки
    UserObjects = 19,         // 19. Объекты USER
    GdiObjects = 20,          // 20. Объекты GDI
    IoReads = 21,             // 21. Операции чтения ввода-вывода
    IoWrites = 22,            // 22. Операции записи ввода-вывода
    IoOther = 23,             // 23. Прочие операции ввода-вывода
    IoReadBytes = 24,         // 24. Прочитано байт при вводе-выводе
    IoWriteBytes = 25,        // 25. Записано байт при вводе-выводе
    IoOtherBytes = 26,        // 26. Прочих байт при вводе-выводе
    ImagePathName = 27,       // 27. Путь к образу
    CommandLine = 28,         // 28. Командная строка
    UacVirtualization = 29,   // 29. Виртуализация UAC
    Description = 30,         // 30. Описание (Default)
    Dep = 31,                 // 31. Предотвращение выполнения данных (DEP)
    NetworkSend = 32,
    NetworkReceive = 33,
    GpuUsage = 34,
    NpuUsage = 35 // Legacy settings (schema 4) only.
}

/// <summary>
/// All 26 columns of the Windows 7 Task Manager "Networking" tab (PDF pp. 30-34).
/// </summary>
public enum NetworkColumnId
{
    AdapterName = 1,                 // 1. Сетевой адаптер (Pinned, Default)
    AdapterDescription = 2,          // 2. Описание адаптера
    NetworkUtilization = 3,          // 3. Использование сети (Default)
    LinkSpeed = 4,                   // 4. Скорость соединения (Default)
    State = 5,                       // 5. Состояние (Default)
    BytesSentThroughput = 6,         // 6. Отправлено байт (пропускная способность)
    BytesReceivedThroughput = 7,     // 7. Получено байт (пропускная способность)
    BytesThroughput = 8,             // 8. Байт (пропускная способность)
    BytesSent = 9,                   // 9. Отправлено байт
    BytesReceived = 10,              // 10. Получено байт
    BytesTotal = 11,                 // 11. Всего байт
    BytesSentPerInterval = 12,       // 12. Отправлено байт/интервал
    BytesReceivedPerInterval = 13,   // 13. Получено байт/интервал
    BytesPerInterval = 14,           // 14. Байт/интервал
    UnicastsSent = 15,               // 15. Отправлено одноадресных
    UnicastsReceived = 16,           // 16. Получено одноадресных
    UnicastsTotal = 17,              // 17. Одноадресные
    UnicastsSentPerInterval = 18,    // 18. Отправлено одноадресных/интервал
    UnicastsReceivedPerInterval = 19,// 19. Получено одноадресных/интервал
    UnicastsPerInterval = 20,        // 20. Одноадресные/интервал
    NonUnicastsSent = 21,            // 21. Отправлено неодноадресных
    NonUnicastsReceived = 22,        // 22. Получено неодноадресных
    NonUnicastsTotal = 23,           // 23. Неодноадресные
    NonUnicastsSentPerInterval = 24, // 24. Отправлено неодноадресных/интервал
    NonUnicastsReceivedPerInterval = 25, // 25. Получено неодноадресных/интервал
    NonUnicastsPerInterval = 26      // 26. Неодноадресные/интервал
}

/// <summary>
/// Columns of the Windows 7 Task Manager "Users" tab (PDF pp. 34-35).
/// </summary>
public enum UserColumnId
{
    UserName = 1,     // Пользователь (Pinned, Default)
    SessionId = 2,    // Код (ID) (Default)
    Status = 3,       // Состояние (Default)
    ClientName = 4,   // Имя клиента (Default)
    SessionType = 5   // Сеанс (Default)
}
