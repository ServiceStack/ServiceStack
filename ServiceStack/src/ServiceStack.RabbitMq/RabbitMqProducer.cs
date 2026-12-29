using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using ServiceStack.Logging;
using ServiceStack.Messaging;

namespace ServiceStack.RabbitMq;

public class RabbitMqProducer : IMessageProducer, IOneWayClient
{
    public static ILog Log = LogManager.GetLogger(typeof(RabbitMqProducer));
    protected readonly RabbitMqMessageFactory msgFactory;
    public int RetryCount { get; set; }
    public Action OnPublishedCallback { get; set; }
    public Action<string, IBasicProperties, IMessage> PublishMessageFilter { get; set; }
    public Action<string, BasicGetResult> GetMessageFilter { get; set; }
    //http://www.rabbitmq.com/blog/2012/04/25/rabbitmq-performance-measurements-part-2/
    //http://www.rabbitmq.com/amqp-0-9-1-reference.html
    public ushort PrefetchCount { get; set; } = 20;

    private readonly object syncRoot = new();
    private IConnection connection;
    public IConnection Connection
    {
        get
        {
            if (connection == null)
            {
                lock (syncRoot)
                {
                    connection ??= msgFactory.ConnectionFactory.CreateConnection();
                }
            }
            return connection;
        }
    }

    private IModel channel;
    public IModel Channel
    {
        get
        {
            if (channel is not { IsOpen: true })
            {
                try
                {
                    channel?.Dispose();
                }
                catch (Exception ex)
                {
                    Log.Error("Error disposing closed RabbitMqProducer model", ex);
                }
                channel = Connection.OpenChannel();
                //prefetch size is no supported by RabbitMQ
                //http://www.rabbitmq.com/specification.html#method-status-basic.qos
                channel.BasicQos(prefetchSize: 0, prefetchCount: PrefetchCount, global: false);
            }
            return channel;
        }
    }

    public RabbitMqProducer(RabbitMqMessageFactory msgFactory)
    {
        this.msgFactory = msgFactory;
    }

    public virtual void Publish<T>(T messageBody)
    {
        if (messageBody is IMessage message)
        {
            Diagnostics.ServiceStack.Init(message);
            Publish(message.ToInQueueName(), message);
        }
        else
        {
            Publish(new Message<T>(messageBody));
        }
    }

    public virtual void Publish<T>(IMessage<T> message)
    {
        Publish(message.ToInQueueName(), message);
    }

    public virtual void Publish(string queueName, IMessage message)
    {
        Publish(queueName, message, QueueNames.Exchange);
    }

    public virtual void SendOneWay(object requestDto)
    {
        Publish(MessageFactory.Create(requestDto));
    }

    public virtual void SendOneWay(string queueName, object requestDto)
    {
        Publish(queueName, MessageFactory.Create(requestDto));
    }

    public virtual void SendAllOneWay(IEnumerable<object> requests)
    {
        if (requests == null) return;
        foreach (var request in requests)
        {
            SendOneWay(request);
        }
    }

    public virtual void Publish(string queueName, IMessage message, string exchange)
    {
        using var activity = MessagingDiagnostics.StartPublish(MessagingDiagnostics.Systems.RabbitMq, queueName, message);
        MessagingDiagnostics.Inject(message);
        try
        {
            var props = Channel.CreateBasicProperties();
            props.Persistent = true;
            props.PopulateFromMessage(message);

            if (message.Meta != null)
            {
                props.Headers ??= new Dictionary<string, object>(); // Keep Error
                foreach (var entry in message.Meta)
                {
                    props.Headers[entry.Key] = entry.Value;
                }
            }

            PublishMessageFilter?.Invoke(queueName, props, message);

            var messageBytes = message.Body.ToJson().ToUtf8Bytes();

            PublishMessage(exchange ?? QueueNames.Exchange,
                routingKey: queueName,
                basicProperties: props, body: messageBytes);

            OnPublishedCallback?.Invoke();
        }
        catch (Exception ex)
        {
            activity.RecordError(ex);
            throw;
        }
    }

    // Declaration state belongs to this client, broker connection and factory configuration.
    readonly ConcurrentDictionary<string, bool> Queues = new();

    public virtual void PublishMessage(string exchange, string routingKey, IBasicProperties basicProperties, byte[] body)
    {
        try
        {
            // In case of server named queues (client declared queue with channel.declare()), assume queue already exists
            //(redeclaration would result in error anyway since queue was marked as exclusive) and publish to default exchange
            if (routingKey.IsServerNamedQueue())
            {
                Channel.BasicPublish("", routingKey, basicProperties, body);
            }
            else
            {
                if (!Queues.ContainsKey(routingKey))
                {
                    Channel.RegisterQueueByName(routingKey, msgFactory.DurableTopicQueues);
                    Queues.TryAdd(routingKey, true);
                }

                Channel.BasicPublish(exchange, routingKey, basicProperties, body);
            }

        }
        catch (OperationInterruptedException ex)
        {
            if (ex.Is404())
            {
                // In case of server named queues (client declared queue with channel.declare()), assume queue already exists (redeclaration would result in error anyway since queue was marked as exclusive) and publish to default exchange
                if (routingKey.IsServerNamedQueue())
                {
                    Channel.BasicPublish("", routingKey, basicProperties, body);
                    return;
                }
                else
                {
                    Channel.RegisterExchangeByName(exchange);

                    Channel.BasicPublish(exchange, routingKey, basicProperties, body);
                    return;
                }
            }
            throw;
        }
    }

    public virtual BasicGetResult GetMessage(string queueName, bool noAck)
    {
        try
        {
            if (!Queues.ContainsKey(queueName))
            {
                Channel.RegisterQueueByName(queueName, msgFactory.DurableTopicQueues);
                Queues.TryAdd(queueName, true);
            }

            var basicMsg = Channel.BasicGet(queueName, autoAck: noAck);

            GetMessageFilter?.Invoke(queueName, basicMsg);

            return basicMsg;
        }
        catch (OperationInterruptedException ex)
        {
            if (ex.Is404())
            {
                Channel.RegisterQueueByName(queueName, msgFactory.DurableTopicQueues);

                return Channel.BasicGet(queueName, autoAck: noAck);
            }
            throw;
        }
    }

    public virtual void Dispose()
    {
        if (channel != null)
        {
            try
            {
                channel.Dispose();
            }
            catch (Exception ex)
            {
                Log.Error("Error trying to dispose RabbitMqProducer model", ex);
            }
            channel = null;
        }
        if (connection != null)
        {
            try
            {
                connection.Dispose();
            }
            catch (Exception ex)
            {
                Log.Error("Error trying to dispose RabbitMqProducer connection", ex);
            }
            connection = null;
        }
    }
}
