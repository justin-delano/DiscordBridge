using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using Newtonsoft.Json;
using Xunit;

namespace DiscordBridge.Tests
{
    public class RowEqualityTests
    {
        [Theory]
        [InlineData(typeof(ChannelInfo))]
        [InlineData(typeof(ServerInfo))]
        [InlineData(typeof(DmInfo))]
        [InlineData(typeof(FriendInfo))]
        [InlineData(typeof(MemberInfo))]
        [InlineData(typeof(VoiceUser))]
        public void Every_stored_row_field_participates_in_comparison(Type type)
        {
            var original = Activator.CreateInstance(type);
            foreach (var property in type.GetProperties().Where(p => p.CanWrite && Attribute.IsDefined(p, typeof(JsonPropertyAttribute))))
            {
                var changed = JsonConvert.DeserializeObject(JsonConvert.SerializeObject(original), type);
                Assert.True(BridgeViewModel.Same(original, changed));
                object value;
                if (property.PropertyType == typeof(string)) value = "different-value";
                else if (property.PropertyType == typeof(bool)) value = !(bool)property.GetValue(changed);
                else if (property.PropertyType == typeof(int)) value = (int)property.GetValue(changed) + 1;
                else if (property.PropertyType == typeof(List<string>)) value = new List<string> { "different-value" };
                else if (property.PropertyType == typeof(List<VoiceUser>)) value = new List<VoiceUser> { new VoiceUser { Name = "different-value" } };
                else throw new InvalidOperationException(type.Name + "." + property.Name + " needs a sample value");
                property.SetValue(changed, value);
                Assert.False(BridgeViewModel.Same(original, changed), type.Name + "." + property.Name + " was ignored");
            }
        }

        [Theory]
        [InlineData(typeof(ChannelInfo))]
        [InlineData(typeof(ServerInfo))]
        [InlineData(typeof(DmInfo))]
        [InlineData(typeof(PostInfo))]
        public void Open_flags_notify_without_replacing_the_row(Type type)
        {
            var row = Activator.CreateInstance(type); var changes = new List<string>();
            ((INotifyPropertyChanged)row).PropertyChanged += (s, e) => changes.Add(e.PropertyName);
            type.GetProperty("IsOpen").SetValue(row, true);
            Assert.Equal(new[] { "IsOpen" }, changes);
        }

        [Fact]
        public void Reconciliation_keeps_equal_instances_across_reorders_and_duplicate_reads()
        {
            var a = new DmInfo { Id = "a", Name = "A" }; var b = new DmInfo { Id = "b", Name = "B" };
            var rows = new ObservableCollection<DmInfo> { a, b };
            BridgeViewModel.Sync(rows, new[] { new DmInfo { Id = "b", Name = "B" }, new DmInfo { Id = "a", Name = "A" }, new DmInfo { Id = "b", Name = "B" } }, d => d.Id);
            Assert.Equal(new[] { b, a }, rows);
            Assert.False(BridgeViewModel.Sync(rows, new[] { new DmInfo { Id = "b", Name = "B" }, new DmInfo { Id = "a", Name = "A" } }, d => d.Id));
        }
    }
}
