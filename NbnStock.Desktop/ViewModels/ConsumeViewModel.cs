
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using NbnStock.Core.Models;
using NbnStock.Core.Repositories;
using NbnStock.Core.Services;

namespace NbnStock.Desktop.ViewModels;

public class ConsumeViewModel : INotifyPropertyChanged
{
    private StockItem? _selectedStockItem;
    private string _quantityInput = "";
    private string _serialInput = "";
    private string _statusMessage = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<StockItem> StockItems { get; } = [];
    
    public ObservableCollection<PendingStockEntry> PendingBatch { get; } = [];

    public int BatchEntryCount => PendingBatch.Count;
    
    public RelayCommand AddConsumableCommand { get; }
    public RelayCommand AddSerialCommand { get; }
    public RelayCommand RemoveSelectedCommand { get; }
    public RelayCommand ClearBatchCommand { get; }
    public RelayCommand ConsumeBatchCommand { get; }
    

    private PendingStockEntry? _selectedBatchEntry;

    public PendingStockEntry? SelectedBatchEntry
    {
        get => _selectedBatchEntry;
        set
        {
            if (_selectedBatchEntry == value)
                return;

            _selectedBatchEntry = value;
            OnPropertyChanged();
        }
    }

    public StockItem? SelectedStockItem
    {
        get => _selectedStockItem;
        set
        {
            if (_selectedStockItem == value)
                return;

            _selectedStockItem = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsSerialisedSelected));
            OnPropertyChanged(nameof(IsConsumableSelected));
            OnPropertyChanged(nameof(AvailableQuantity));
        }
    }

    public bool IsSerialisedSelected =>
        SelectedStockItem?.IsSerialised == true;

    public bool IsConsumableSelected =>
        SelectedStockItem is { IsSerialised: false };

    public int AvailableQuantity =>
        SelectedStockItem?.Quantity ?? 0;

    public string QuantityInput
    {
        get => _quantityInput;
        set
        {
            if (_quantityInput == value)
                return;

            _quantityInput = value;
            OnPropertyChanged();
        }
    }

    public string SerialInput
    {
        get => _serialInput;
        set
        {
            if (_serialInput == value)
                return;

            _serialInput = value;
            OnPropertyChanged();
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set
        {
            if (_statusMessage == value)
                return;

            _statusMessage = value;
            OnPropertyChanged();
        }
    }

    public ConsumeViewModel()
    {
        LoadStockItems();
        PendingBatch.CollectionChanged += (_, _) => OnPropertyChanged(nameof(BatchEntryCount));

        AddConsumableCommand = new RelayCommand(AddConsumable);
        AddSerialCommand = new RelayCommand(AddSerial);
        RemoveSelectedCommand = new RelayCommand(RemoveSelected);
        ClearBatchCommand = new RelayCommand(ClearBatch);
        ConsumeBatchCommand = new RelayCommand(ConsumeBatch);
    }

    private void AddSerial()
    {
        if (SelectedStockItem is not { IsSerialised: true } item)
        {
            StatusMessage = "Select a serialised stock item.";
            return;
        }

        var serial = SerialInput.Trim();
        if (serial.StartsWith("S", StringComparison.OrdinalIgnoreCase))
            serial = serial[1..];

        if (string.IsNullOrWhiteSpace(serial))
        {
            StatusMessage = "Enter a serial number.";
            return;
        }

        if (PendingBatch.Any(entry => entry.IsSerialised &&
                string.Equals(entry.SerialNumber, serial, StringComparison.OrdinalIgnoreCase)))
        {
            StatusMessage = $"Serial {serial} is already in the batch.";
            SerialInput = "";
            return;
        }

        var repository = new SerialisedUnitRepository();
        var unit = repository.GetSerialisedUnitBySerial(serial);
        SerialInput = "";

        if (unit == null)
        {
            StatusMessage = $"Serial {serial} was not found in inventory.";
            return;
        }

        if (unit.StockItemId != item.Id)
        {
            StatusMessage = $"Serial {serial} belongs to a different stock item.";
            return;
        }

        if (unit.Status != UnitStatus.OnHand)
        {
            StatusMessage = $"Cannot consume serial {serial}. Its current status is {unit.Status}.";
            return;
        }

        PendingBatch.Add(new PendingStockEntry
        {
            StockItemId = item.Id,
            ItemCode = item.ItemCode,
            Name = item.Name,
            IsSerialised = true,
            Quantity = 1,
            SerialNumber = unit.SerialNumber
        });

        StatusMessage = $"Added {item.Name} ({unit.SerialNumber}) to the batch.";
    }

    private void AddConsumable()
    {
        if (SelectedStockItem is not { IsSerialised: false } item)
        {
            StatusMessage = "Select a consumable stock item.";
            return;
        }

        if (!int.TryParse(QuantityInput, out var quantity) || quantity <= 0)
        {
            StatusMessage = "Enter a quantity greater than zero.";
            return;
        }

        var stagedQuantity = PendingBatch
            .Where(entry => !entry.IsSerialised && entry.StockItemId == item.Id)
            .Sum(entry => (long)entry.Quantity);
        var remainingQuantity = Math.Max(0, item.Quantity - stagedQuantity);

        if (quantity > remainingQuantity)
        {
            StatusMessage = $"Only {remainingQuantity} available to stage for {item.Name}.";
            return;
        }

        PendingBatch.Add(new PendingStockEntry
        {
            StockItemId = item.Id,
            ItemCode = item.ItemCode,
            Name = item.Name,
            IsSerialised = false,
            Quantity = quantity,
            SerialNumber = "N/A"
        });

        StatusMessage = $"Added {quantity} × {item.Name} to the batch.";
        QuantityInput = "";
    }

    private void RemoveSelected()
    {
        var removedEntry = SelectedBatchEntry;
        if (removedEntry == null)
        {
            StatusMessage = "Select an item to remove.";
            return;
        }

        PendingBatch.Remove(removedEntry);
        SelectedBatchEntry = null;

        StatusMessage = removedEntry.IsSerialised
            ? $"Removed {removedEntry.Name} ({removedEntry.SerialNumber}) from the batch."
            : $"Removed {removedEntry.Quantity} × {removedEntry.Name} from the batch.";
    }

    private void ClearBatch()
    {
        PendingBatch.Clear();
        SelectedBatchEntry = null;
        StatusMessage = "Batch cleared.";
    }

    private void ConsumeBatch()
    {
        if (PendingBatch.Count == 0)
        {
            StatusMessage = "There are no items to consume.";
            return;
        }

        var stockRepository = new StockRepository();
        var serialisedRepository = new SerialisedUnitRepository();
        var selectedStockItemId = SelectedStockItem?.Id;
        var savedCount = 0;

        try
        {
            while (PendingBatch.Count > 0)
            {
                var entry = PendingBatch[0];
                if (entry.IsSerialised)
                    serialisedRepository.MarkUnitInstalled(entry.SerialNumber);
                else
                    stockRepository.ConsumeStock(entry.StockItemId, entry.Quantity);

                PendingBatch.RemoveAt(0);
                savedCount++;
            }

            SelectedBatchEntry = null;
            StatusMessage = $"Recorded consumption for {savedCount} batch entries.";
        }
        catch (Exception ex)
        {
            SelectedBatchEntry = PendingBatch.FirstOrDefault();
            StatusMessage = $"Saved {savedCount} entries. Stopped with {PendingBatch.Count} pending: {ex.Message}";
        }

        try
        {
            LoadStockItems();
            SelectedStockItem = StockItems.FirstOrDefault(item => item.Id == selectedStockItemId);
        }
        catch (Exception ex)
        {
            StatusMessage += $" Could not refresh available stock: {ex.Message}";
        }
    }

    private void LoadStockItems()
    {
        var inventoryService = new InventoryService();

        var sortedItems = inventoryService
            .GetCurrentInventory()
            .OrderByDescending(item => item.IsSerialised)
            .ThenBy(item => item.SupplyType == SupplyType.TechSupplied ? 1 : 0)
            .ThenBy(item => GetCategorySortWeight(item.Category))
            .ThenBy(item => item.Name)
            .ToList();

        StockItems.Clear();

        foreach (var item in sortedItems)
        {
            StockItems.Add(item);
        }
    }

    private static int GetCategorySortWeight(string? category)
    {
        return category?.ToLowerInvariant() switch
        {
            "mounts" => 1,
            "cabling" => 2,
            "hardware" => 3,
            _ => 4
        };
    }

    private void OnPropertyChanged(
        [CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(propertyName));
    }
}
