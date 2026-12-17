using Xunit;

// Тести змінюють спільний стан (мова Loc, налаштування AppSettings.Current, тимчасова папка),
// тому паралельний запуск вимкнено.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
