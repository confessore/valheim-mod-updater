namespace ValheimModUpdater;

internal static class ModBatchProcessor
{
    public static async Task<IReadOnlyList<ModBatchItemResult>> RunAsync(
        IEnumerable<ModBatchItem> items,
        Func<ModBatchItem, Task<ModBatchItemResult>> processItem,
        Action<int, int, ModBatchItem, bool>? reportProgress = null)
    {
        var batch = items.ToList();
        var results = new List<ModBatchItemResult>();
        for (var index = 0; index < batch.Count; index++)
        {
            var item = batch[index];
            reportProgress?.Invoke(index, batch.Count, item, false);
            try
            {
                results.Add(await processItem(item));
            }
            catch (Exception exception)
            {
                results.Add(new ModBatchItemResult
                {
                    Key = item.Key,
                    Action = item.Action,
                    Success = false,
                    Message = exception.Message
                });
            }
            reportProgress?.Invoke(index + 1, batch.Count, item, true);
        }
        return results;
    }
}
