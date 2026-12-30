using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using TinyDb.Attributes;

namespace JxTerminal.Models;

[Entity("connection_groups")]
public partial class ConnectionGroup
{
    [Id]
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    [JsonInclude]
    [BsonIgnore]
    public ObservableCollection<SavedConnection> Connections { get; set; } = new();

    public List<SavedConnection> SavedConnections
    {
        get => new(Connections);
        set
        {
            Connections.Clear();
            if (value != null)
            {
                foreach (var item in value) Connections.Add(item);
            }
        }
    }

    public ConnectionGroup()
    {
        Name = "New Group";
    }

    public ConnectionGroup(string name)
    {
        Name = name;
    }
}
