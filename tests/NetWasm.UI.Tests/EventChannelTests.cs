using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

public class EventChannelTests : RendererTest
{
    [Fact]
    public void Subscribers_in_components_update_the_dom_and_unsubscribe_on_unmount()
    {
        var messages = new EventChannel<string>();
        App.Mount(new Lambda(() =>
        {
            var last = new Signal<string>("none");
            var count = new Signal<int>(0);
            messages.Subscribe(m => last.Value = m);
            messages.Subscribe(_ => count.Value++);
            return Div(Text(() => $"{last.Value} {count.Value}"));
        }), "#app");

        messages.Publish("a");
        messages.Publish("a");
        Assert.Equal("<div>a 2</div>", Dom.Html);

        App.Unmount();
        Assert.False(messages.HasSubscribers);
    }

    [Fact]
    public void A_channel_registered_as_a_service_reaches_injecting_components()
    {
        var channel = new EventChannel<string>();
        var services = new Services().Add(channel);
        App.Mount(new Lambda(() =>
        {
            var toast = new Signal<string>("");
            Inject<EventChannel<string>>().Subscribe(m => toast.Value = m);
            return P(Text(() => toast.Value));
        }), "#app", services);

        channel.Publish("hello");

        Assert.Equal("<p>hello</p>", Dom.Html);
    }

    [Fact]
    public void One_publish_sends_one_batch()
    {
        var messages = new EventChannel<int>();
        App.Mount(new Lambda(() =>
        {
            var a = new Signal<int>(0);
            var b = new Signal<int>(0);
            messages.Subscribe(v => a.Value = v);
            messages.Subscribe(v => b.Value = v * 2);
            return Div(Text(() => $"{a.Value} {b.Value}"));
        }), "#app");
        var batches = 0;
        Scheduler.Flushed += Count;
        try
        {
            messages.Publish(3);
        }
        finally
        {
            Scheduler.Flushed -= Count;
        }

        Assert.Equal(1, batches);
        Assert.Equal("<div>3 6</div>", Dom.Html);

        void Count() => batches++;
    }

    [Fact]
    public void Unsubscribing_during_publish_skips_that_handler_and_new_subscribers_wait_for_the_next()
    {
        var messages = new EventChannel<int>();
        var seen = new List<string>();
        IDisposable second = null!;
        messages.Subscribe(v =>
        {
            seen.Add($"first {v}");
            second.Dispose();
            messages.Subscribe(w => seen.Add($"late {w}"));
        });
        second = messages.Subscribe(v => seen.Add($"second {v}"));

        messages.Publish(1);

        Assert.Equal(["first 1"], seen);
    }

    [Fact]
    public void A_throwing_handler_goes_to_its_error_boundary_and_the_others_still_run()
    {
        var messages = new EventChannel<string>();
        var others = 0;
        App.Mount(new Lambda(() => Div(ErrorBoundary(
            () =>
            {
                messages.Subscribe(m => throw new InvalidOperationException(m));
                return Span("ok");
            },
            e => P("Error: " + e.Message)))), "#app");
        messages.Subscribe(_ => others++);

        messages.Publish("boom");

        Assert.Equal("<div><p>Error: boom</p><!----></div>", Dom.Html);
        Assert.Equal(1, others);
    }

    [Fact]
    public void Handlers_are_untracked_and_effects_resubscribe_on_each_run()
    {
        var messages = new EventChannel<int>();
        var trigger = new Signal<int>(0);
        var read = new Signal<int>(0);
        var effectRuns = 0;
        var handled = new List<int>();
        using var scope = new Scope();
        scope.Run(() =>
        {
            _ = new Effect(() =>
            {
                effectRuns++;
                var t = trigger.Value;
                messages.Subscribe(v => handled.Add(v + t + read.Value));
            });
        });

        trigger.Value = 10;
        messages.Publish(1);
        read.Value = 5;

        Assert.Equal([11], handled);
        Assert.Equal(2, effectRuns);

        scope.Dispose();
        Assert.False(messages.HasSubscribers);
    }

    [Fact]
    public void Publishing_from_an_effect_does_not_track_what_handlers_read()
    {
        var messages = new EventChannel<int>();
        var read = new Signal<int>(0);
        var source = new Signal<int>(0);
        var effectRuns = 0;
        using var sub = messages.Subscribe(_ => _ = read.Value);
        using var scope = new Scope();
        scope.Run(() =>
        {
            _ = new Effect(() =>
            {
                effectRuns++;
                messages.Publish(source.Value);
            });
        });

        read.Value = 1;
        Assert.Equal(1, effectRuns);
        source.Value = 1;
        Assert.Equal(2, effectRuns);
    }

    [Fact]
    public void Outside_a_scope_the_handle_unsubscribes()
    {
        var messages = new EventChannel<int>();
        var total = 0;
        var sub = messages.Subscribe(v => total += v);

        messages.Publish(1);
        sub.Dispose();
        sub.Dispose();
        messages.Publish(2);

        Assert.Equal(1, total);
        Assert.False(messages.HasSubscribers);
        Assert.Throws<ArgumentNullException>(() => messages.Subscribe(null!));
    }

    [Fact]
    public void Nested_publishes_run_immediately()
    {
        var first = new EventChannel<int>();
        var second = new EventChannel<int>();
        var order = new List<string>();
        using var a = first.Subscribe(v =>
        {
            order.Add("first");
            second.Publish(v);
            order.Add("first done");
        });
        using var b = second.Subscribe(_ => order.Add("second"));

        first.Publish(1);

        Assert.Equal(["first", "second", "first done"], order);
    }

    // --- Many subscribers ---------------------------------------------------------------------------------------

    // The slots the channel holds on to, used or not.
    private static int Capacity(EventChannel<int> channel) =>
        ((Array)typeof(EventChannel).GetField("subscriptions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(channel)!).Length;

    [Theory]
    [InlineData("first to last")]
    [InlineData("last to first")]
    [InlineData("random")]
    public void Subscribing_and_unsubscribing_many_costs_the_same_for_each(string order)
    {
        const int count = 5_000;
        var channel = new EventChannel<int>();
        var subscriptions = new IDisposable[count];
        var before = GC.GetAllocatedBytesForCurrentThread();

        for (var i = 0; i < count; i++)
        {
            subscriptions[i] = channel.Subscribe(static _ => { });
        }

        if (order == "last to first")
        {
            Array.Reverse(subscriptions);
        }
        else if (order == "random")
        {
            new Random(20261228).Shuffle(subscriptions);
        }

        foreach (var subscription in subscriptions)
        {
            subscription.Dispose();
        }

        // A copy of the subscriptions for each one would be about 200 MB.
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 2_000_000, $"{allocated} bytes");
        Assert.False(channel.HasSubscribers);
        Assert.True(Capacity(channel) <= 64, "the channel keeps the memory of subscriptions that ended");
    }

    [Fact]
    public void Handlers_run_in_subscription_order_whatever_came_and_went()
    {
        var random = new Random(20261228);
        var channel = new EventChannel<int>();
        var expected = new List<(int Id, IDisposable Subscription)>();
        var seen = new List<int>();
        for (var round = 0; round < 300; round++)
        {
            var growing = round / 50 % 2 == 0;
            for (var change = random.Next(20); change > 0; change--)
            {
                if (expected.Count == 0 || random.Next(10) < (growing ? 7 : 2))
                {
                    var id = round * 100 + change;
                    expected.Add((id, channel.Subscribe(_ => seen.Add(id))));
                }
                else
                {
                    var at = random.Next(expected.Count);
                    expected[at].Subscription.Dispose();
                    expected.RemoveAt(at);
                }
            }

            seen.Clear();
            channel.Publish(round);

            Assert.Equal(expected.Select(e => e.Id), seen);
            Assert.Equal(expected.Count > 0, channel.HasSubscribers);
        }
    }

    [Fact]
    public void Handlers_that_unsubscribe_most_others_and_subscribe_new_ones_during_a_publish_reach_only_who_is_left()
    {
        // More than half end during the publish, so the channel closes the gaps while it runs.
        var channel = new EventChannel<int>();
        var seen = new List<string>();
        var others = new List<IDisposable>();
        var first = true;
        using var starter = channel.Subscribe(message =>
        {
            seen.Add("starter " + message);
            if (first)
            {
                first = false;
                for (var i = 0; i < 90; i++)
                {
                    others[i].Dispose();
                    channel.Subscribe(m => seen.Add("new " + m));
                }
            }
        });
        for (var i = 0; i < 100; i++)
        {
            var id = i;
            others.Add(channel.Subscribe(m => seen.Add($"{id} {m}")));
        }

        channel.Publish(1);
        Assert.Equal(["starter 1", .. Enumerable.Range(90, 10).Select(i => i + " 1")], seen);

        seen.Clear();
        channel.Publish(2);
        Assert.Equal(["starter 2", .. Enumerable.Range(90, 10).Select(i => i + " 2"), .. Enumerable.Repeat("new 2", 90)], seen);
    }

    [Fact]
    public void A_publish_inside_a_publish_of_the_same_channel_reaches_each_subscriber_left_once()
    {
        var channel = new EventChannel<int>();
        var seen = new List<string>();
        var others = new List<IDisposable>();
        using var starter = channel.Subscribe(message =>
        {
            seen.Add("starter " + message);
            if (message == 1)
            {
                for (var i = 0; i < 35; i++)
                {
                    others[i].Dispose();
                }

                channel.Publish(2);
            }
        });
        for (var i = 0; i < 40; i++)
        {
            var id = i;
            others.Add(channel.Subscribe(m => seen.Add($"{id} {m}")));
        }

        channel.Publish(1);

        Assert.Equal(
            ["starter 1", "starter 2", .. Enumerable.Range(35, 5).Select(i => i + " 2"), .. Enumerable.Range(35, 5).Select(i => i + " 1")], seen);
    }

    [Fact]
    public void A_subscription_that_ended_is_not_kept_alive_by_the_channel()
    {
        var channel = new EventChannel<int>();
        using var stays = channel.Subscribe(_ => { });
        var gone = SubscribeAndEnd(channel);
        using var after = channel.Subscribe(_ => { });

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(gone.IsAlive);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference SubscribeAndEnd(EventChannel<int> channel)
    {
        var captured = new List<int>();
        channel.Subscribe(captured.Add).Dispose();
        return new WeakReference(captured);
    }

    [Fact]
    public async Task A_channel_shared_by_threads_keeps_every_subscription_that_did_not_end()
    {
        // An app may keep a channel for all renders of a server. Renders subscribe and unsubscribe on their own threads
        // while a message is published; the subscriptions of one must not end or hide those of another.
        var channel = new EventChannel<int>();
        var received = new int[8];
        var kept = Enumerable.Range(0, received.Length).Select(i => channel.Subscribe(_ => received[i]++)).ToArray();
        using var start = new Barrier(5);
        var others = Enumerable.Range(0, 4).Select(t => Task.Factory.StartNew(() =>
        {
            var random = new Random(t);
            var mine = new List<IDisposable>();
            start.SignalAndWait();
            for (var i = 0; i < 20_000; i++)
            {
                if (mine.Count == 0 || random.Next(100) < 50)
                {
                    mine.Add(channel.Subscribe(static _ => { }));
                }
                else
                {
                    var at = random.Next(mine.Count);
                    mine[at].Dispose();
                    mine.RemoveAt(at);
                }
            }

            mine.ForEach(s => s.Dispose());
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();

        start.SignalAndWait();
        const int messages = 500;
        for (var i = 0; i < messages; i++)
        {
            channel.Publish(i);
        }

        await Task.WhenAll(others);
        Assert.All(received, n => Assert.Equal(messages, n));

        foreach (var subscription in kept)
        {
            subscription.Dispose();
        }

        Assert.False(channel.HasSubscribers);
    }

    [Fact]
    public void A_subscription_removed_a_second_time_does_not_end_the_one_in_its_old_slot()
    {
        // What the slower of two threads that dispose one subscription does, after the slots were closed up.
        var channel = new EventChannel<int>();
        var received = 0;
        var many = Enumerable.Range(0, 20).Select(_ => channel.Subscribe(static _ => { })).ToList();
        var others = Enumerable.Range(0, 5).Select(_ => channel.Subscribe(_ => received++)).ToList();
        many.ForEach(s => s.Dispose());

        many.ForEach(s => channel.Remove((EventSubscription)s));
        channel.Publish(1);

        Assert.Equal(5, received);
        others.ForEach(s => s.Dispose());
        Assert.False(channel.HasSubscribers);
    }

    [Fact]
    public void Ending_one_subscription_from_many_threads_at_once_ends_no_other()
    {
        for (var round = 0; round < 200; round++)
        {
            var channel = new EventChannel<int>();
            var received = 0;
            var ending = channel.Subscribe(static _ => { });
            using var stays = channel.Subscribe(_ => received++);

            Parallel.For(0, 4, _ => ending.Dispose());
            channel.Publish(1);

            Assert.Equal(1, received);
            Assert.True(channel.HasSubscribers);
        }
    }

    [Fact]
    public void Subscriptions_that_come_and_go_during_a_long_publish_do_not_add_up()
    {
        var channel = new EventChannel<int>();
        var most = 0;
        var wrong = 0;
        using var busy = channel.Subscribe(_ =>
        {
            for (var i = 0; i < 10_000; i++)
            {
                channel.Subscribe(_ => wrong++).Dispose();
                most = Math.Max(most, Capacity(channel));
            }
        });

        channel.Publish(1);

        Assert.Equal(0, wrong);
        Assert.InRange(most, 1, 64);
    }

    [Fact]
    public void Disposing_a_subscription_again_does_not_end_the_one_that_took_its_place()
    {
        var channel = new EventChannel<int>();
        var seen = new List<int>();
        var first = channel.Subscribe(_ => seen.Add(1));
        first.Dispose();
        using var second = channel.Subscribe(_ => seen.Add(2));

        first.Dispose();
        channel.Publish(0);

        Assert.Equal([2], seen);
    }

    [Fact]
    public void Subscribing_far_more_than_the_channel_holds_during_a_publish_reaches_the_later_handlers_of_that_publish()
    {
        // The array is replaced under the running publish.
        var channel = new EventChannel<int>();
        var seen = new List<string>();
        IDisposable? later = null;
        using var grows = channel.Subscribe(m =>
        {
            if (m == 1)
            {
                for (var i = 0; i < 500; i++)
                {
                    channel.Subscribe(static _ => { });
                }

                later!.Dispose();   // after the array was replaced
            }
        });
        using var kept = channel.Subscribe(m => seen.Add("kept " + m));
        later = channel.Subscribe(m => seen.Add("later " + m));

        channel.Publish(1);
        channel.Publish(2);

        Assert.Equal(["kept 1", "kept 2"], seen);
    }

    [Fact]
    public void Handlers_that_throw_leave_the_channel_able_to_close_its_gaps()
    {
        var channel = new EventChannel<int>();
        var seen = 0;
        var subscriptions = new List<IDisposable>();
        for (var i = 0; i < 1_000; i++)
        {
            subscriptions.Add(channel.Subscribe(_ => throw new InvalidOperationException("handler")));
        }

        using var last = channel.Subscribe(_ => seen++);
        Assert.ThrowsAny<Exception>(() => channel.Publish(1));
        seen = 0;
        subscriptions.ForEach(s => s.Dispose());
        channel.Publish(2);

        Assert.Equal(1, seen);
        Assert.True(Capacity(channel) <= 64, "the channel keeps the slots of handlers that ended");
    }

    [Fact]
    public void Subscriptions_whose_component_is_gone_end_at_the_next_message_and_the_others_keep_their_order()
    {
        // Made in event handlers, so no cleanup ends them: the publish that finds the component gone does.
        var channel = new EventChannel<int>();
        var seen = new List<string>();
        var shown = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(
            When(() => shown.Value, () => Span(new Lambda(() => Button(OnClick(() =>
            {
                for (var i = 0; i < 40; i++)
                {
                    channel.Subscribe(m => seen.Add("gone " + m));
                }
            }), "subscribe")))))), "#app");
        using var before = channel.Subscribe(m => seen.Add("before " + m));
        Fire(Dom.Query("button")!, "click");
        using var after = channel.Subscribe(m => seen.Add("after " + m));
        shown.Value = false;
        seen.Clear();

        channel.Publish(1);
        channel.Publish(2);

        Assert.Equal(["before 1", "after 1", "before 2", "after 2"], seen);
        Assert.True(Capacity(channel) <= 64);
    }
}
